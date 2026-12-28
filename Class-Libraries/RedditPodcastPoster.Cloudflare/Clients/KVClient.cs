using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Cloudflare.Configuration;
using RedditPodcastPoster.Cloudflare.Models;

namespace RedditPodcastPoster.Cloudflare.Clients;

public class KVClient(
    HttpClient httpClient,
    IOptions<CloudFlareOptions> cloudFlareOptions,
    ILogger<KVClient> logger
) : IKVClient
{
    private static readonly JsonSerializerOptions JsonSerializerOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private const int LoggedBodyLength = 300;

    /// <summary>The most keys one <c>bulk/get</c> call takes.</summary>
    private const int BulkGetBatchSize = 100;
    private readonly CloudFlareOptions _cloudFlareOptions = cloudFlareOptions.Value;

    public async Task<KVRecord?> ReadWithMetaData(string key, string namespaceId)
    {
        logger.LogInformation("{ReadWithMetaDataName}. Reading from KV. Key '{Key}'.", nameof(ReadWithMetaData), key);
        var url = GetReadMetadataUrl(_cloudFlareOptions.AccountId, namespaceId, key);
        using var request = new HttpRequestMessage();
        request.Method = HttpMethod.Get;
        request.RequestUri = url;
        request.Headers.Add("Authorization", $"Bearer {_cloudFlareOptions.KVApiToken}");
        var result = await httpClient.SendAsync(request);
        var json = await result.Content.ReadAsStringAsync();
        if (result.StatusCode != HttpStatusCode.OK && result.StatusCode != HttpStatusCode.NotFound)
        {
            logger.LogError(
                "{ReadWithMetaDataName} KV metadata read unsuccessful. Key '{Key}'. Status-code: {ResultStatusCode}. Response-body '{ResponseBody}'.",
                nameof(ReadWithMetaData), key, result.StatusCode, Shortened(json));
        }

        return KVMetadataResponseParser.Parse(result.StatusCode, json, key, JsonSerializerOptions);
    }

    public async Task<string?> Read(string key, string namespaceId)
    {
        logger.LogInformation("{ReadName}. Reading from KV. Key '{Key}'.", nameof(Read), key);
        var values = await ReadValues([key], namespaceId);
        return values.TryGetValue(key, out var value) && !string.IsNullOrEmpty(value) ? value : null;
    }

    /// <summary>
    /// Values by key. The keys travel in the body, never in the URL: the edge refuses some keys as part of a path, for
    /// example one ending in dots (#2258). A key that does not exist has no entry, or a null one.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, string?>> ReadValues(
        IReadOnlyCollection<string> keys, string namespaceId)
    {
        using var request = new HttpRequestMessage();
        request.Method = HttpMethod.Post;
        request.RequestUri = GetBulkReadUrl(_cloudFlareOptions.AccountId, namespaceId);
        request.Headers.Add("Authorization", $"Bearer {_cloudFlareOptions.KVApiToken}");
        request.Content = new StringContent(JsonSerializer.Serialize(new { keys }), Encoding.UTF8, "application/json");
        var result = await httpClient.SendAsync(request);
        if (result.StatusCode != HttpStatusCode.OK)
        {
            throw await Refused(result, "read-values");
        }

        var response = JsonSerializer.Deserialize<CloudflareApiResponse<KVValues>>(
            await result.Content.ReadAsStringAsync());
        return response is { Success: true, Result.Values: { } values }
            ? values
            : throw new InvalidOperationException("Unable to parse kv-bulk-get response");
    }

    public async Task<WriteResult> Write(IEnumerable<KVRecord> records, string namespaceId)
    {
        var url = GetBulkWriteUrl(_cloudFlareOptions.AccountId, namespaceId);
        using var request = new HttpRequestMessage();
        request.Method = HttpMethod.Put;
        request.RequestUri = url;
        request.Headers.Add("Authorization", $"Bearer {_cloudFlareOptions.KVApiToken}");

        var requestContent = JsonContent.Create(records, options: JsonSerializerOptions);
        request.Content = requestContent;
        var result = await httpClient.SendAsync(request);
        var applied = await Applied(result);
        if (!applied)
        {
            logger.LogError(
                "{WriteName} KV-write unsuccessful. Write-Bulk. Status-code: {ResultStatusCode}. Response-body '{ReadAsStringAsync}'.",
                nameof(Write), result.StatusCode, Shortened(await result.Content.ReadAsStringAsync()));
        }

        return new WriteResult(applied);
    }

    public async Task<WriteResult> Write(KVRecord record, string namespaceId)
    {
        // A record without metadata is written through the bulk route, which carries the key in the body (#2258).
        if (record.Metadata == null)
        {
            return await Write([record], namespaceId);
        }

        var url = GetWriteUrl(_cloudFlareOptions.AccountId, namespaceId, record.Key);
        using var request = new HttpRequestMessage();
        request.Method = HttpMethod.Put;
        request.RequestUri = url;
        request.Headers.Add("Authorization", $"Bearer {_cloudFlareOptions.KVApiToken}");
        var requestContent = new MultipartFormDataContent();
        requestContent.Add(new StringContent(record.Value), "value");
        var metaData = JsonSerializer.Serialize(record.Metadata, JsonSerializerOptions);
        requestContent.Add(new StringContent(metaData), "metadata");
        request.Content = requestContent;
        var result = await httpClient.SendAsync(request);
        if (result.StatusCode != HttpStatusCode.OK)
        {
            logger.LogError(
                "{WriteName} KV-write unsuccessful. Write-Single. Status-code: {ResultStatusCode}. Response-body '{ReadAsStringAsync}'.",
                nameof(Write), result.StatusCode, Shortened(await result.Content.ReadAsStringAsync()));
        }

        return new WriteResult(result.StatusCode == HttpStatusCode.OK);
    }

    public async Task<IDictionary<string, string>> GetAll(string namespaceId)
    {
        var records = new Dictionary<string, string>();
        foreach (var batch in (await ListKeys(namespaceId)).Chunk(BulkGetBatchSize))
        {
            var values = await ReadValues(batch, namespaceId);
            foreach (var key in batch)
            {
                // Never a partial list: callers take an absent key to mean there is no redirect.
                if (!values.TryGetValue(key, out var value) || string.IsNullOrEmpty(value))
                {
                    throw new InvalidOperationException($"Unable to parse kv-record with key '{key}'.");
                }

                records.Add(key, value);
            }
        }

        return records;
    }

    private async Task<IReadOnlyList<string>> ListKeys(string namespaceId)
    {
        var keys = new List<string>();
        var seenCursors = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        do
        {
            using var request = new HttpRequestMessage();
            request.Method = HttpMethod.Get;
            request.RequestUri = GetAllKeysUrl(_cloudFlareOptions.AccountId, namespaceId, cursor);
            request.Headers.Add("Authorization", $"Bearer {_cloudFlareOptions.KVApiToken}");
            var result = await httpClient.SendAsync(request);
            if (result.StatusCode != HttpStatusCode.OK)
            {
                throw await Refused(result, "list-keys");
            }

            var page = JsonSerializer.Deserialize<KVList>(await result.Content.ReadAsStringAsync());
            if (page?.Result == null)
            {
                throw new InvalidOperationException("Unable to parse kv-key-list response");
            }

            keys.AddRange(page.Result.Select(x => x.Name));
            cursor = page.ResultInfo?.Cursor;
            if (!string.IsNullOrEmpty(cursor) && !seenCursors.Add(cursor))
            {
                throw new InvalidOperationException("The kv-key-list cursor repeated.");
            }
        } while (!string.IsNullOrEmpty(cursor));

        return keys;
    }

    public async Task<DeleteResult> Delete(string keyName, string namespaceId) =>
        // The bulk route carries the key in the body (#2258).
        await Delete([keyName], namespaceId);

    public async Task<DeleteResult> Delete(IEnumerable<string> keys, string namespaceId)
    {
        var url = GetKeyBulkDeleteUrl(_cloudFlareOptions.AccountId, namespaceId);
        using var request = new HttpRequestMessage();
        request.Method = HttpMethod.Post;
        request.RequestUri = url;
        request.Headers.Add("Authorization", $"Bearer {_cloudFlareOptions.KVApiToken}");
        request.Content = new StringContent(JsonSerializer.Serialize(keys), Encoding.UTF8, "application/json");
        try
        {
            var result = await httpClient.SendAsync(request);
            var applied = await Applied(result);
            if (!applied)
            {
                logger.LogError(
                    "{method} KV-bulk-delete unsuccessful. Delete-Keys. Status-code: {ResultStatusCode}. Response-body '{ReadAsStringAsync}'. Keys: {Keys}",
                    nameof(Delete), result.StatusCode, Shortened(await result.Content.ReadAsStringAsync()), string.Join(", ", keys));
            }

            return new DeleteResult(applied);
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "{method} KV-delete unsuccessful. Delete-Keys. Exception occurred. Keys: {Keys}",
                nameof(Delete), string.Join(", ", keys));
            return new DeleteResult(false);
        }
    }


    /// <summary>
    /// Whether a bulk write or delete applied every key: a 200 that does not report success, or that lists
    /// unsuccessful keys, did not.
    /// </summary>
    private static async Task<bool> Applied(HttpResponseMessage result)
    {
        if (result.StatusCode != HttpStatusCode.OK)
        {
            return false;
        }

        try
        {
            var response = JsonSerializer.Deserialize<CloudflareApiResponse<KVBulkResult>>(
                await result.Content.ReadAsStringAsync());
            return response is { Success: true } && response.Result?.UnsuccessfulKeys is null or { Length: 0 };
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// The failure of a read Cloudflare did not serve (#2193). It is thrown rather than parsed: the body may be an HTML
    /// page, and no caller may take a refusal for an empty list or for a value.
    /// </summary>
    private async Task<HttpRequestException> Refused(HttpResponseMessage result, string operation)
    {
        var ray = result.Headers.TryGetValues("cf-ray", out var values) ? string.Join(",", values) : "none";
        logger.LogError(
            "KV {Operation} unsuccessful. Status-code: {ResultStatusCode}. CF-Ray '{CfRay}'. Response-body '{ResponseBody}'.",
            operation, result.StatusCode, ray, Shortened(await result.Content.ReadAsStringAsync()));
        return new HttpRequestException(
            $"Cloudflare KV {operation} failed with status {(int) result.StatusCode} ({result.StatusCode}).",
            null,
            result.StatusCode);
    }

    private static string Shortened(string body) =>
        body.Length <= LoggedBodyLength ? body : $"{body[..LoggedBodyLength]}... ({body.Length} characters)";

    private Uri GetKeyBulkDeleteUrl(string accountId, string namespaceId)
    {
        return new Uri(
            $"https://api.cloudflare.com/client/v4/accounts/{accountId}/storage/kv/namespaces/{namespaceId}/bulk/delete");
    }

    private Uri GetBulkReadUrl(string accountId, string namespaceId)
    {
        return new Uri(
            $"https://api.cloudflare.com/client/v4/accounts/{accountId}/storage/kv/namespaces/{namespaceId}/bulk/get");
    }


    private Uri GetBulkWriteUrl(string accountId, string namespaceId)
    {
        return new Uri(
            $"https://api.cloudflare.com/client/v4/accounts/{accountId}/storage/kv/namespaces/{namespaceId}/bulk");
    }

    private Uri GetWriteUrl(string accountId, string namespaceId, string keyName)
    {
        return new Uri(
            $"https://api.cloudflare.com/client/v4/accounts/{accountId}/storage/kv/namespaces/{namespaceId}/values/{Uri.EscapeDataString(keyName)}");
    }

    private Uri GetReadMetadataUrl(string accountId, string namespaceId, string keyName)
    {
        var keyArg = Uri.EscapeDataString(keyName);
        var uriString =
            $"https://api.cloudflare.com/client/v4/accounts/{accountId}/storage/kv/namespaces/{namespaceId}/metadata/{keyArg}";
        var uri = new Uri(uriString);
        return uri;
    }

    private Uri GetAllKeysUrl(string accountId, string namespaceId, string? cursor)
    {
        var query = string.IsNullOrEmpty(cursor) ? string.Empty : $"?cursor={Uri.EscapeDataString(cursor)}";
        return new Uri(
            $"https://api.cloudflare.com/client/v4/accounts/{accountId}/storage/kv/namespaces/{namespaceId}/keys{query}");
    }
}
