using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace EpisodeLanguageRedetectApply;

/// <summary>What the route answered. <see cref="SearchIndexerState"/> is from the 202 body.</summary>
public sealed record LanguageWriteResult(bool Accepted, int Status, string? SearchIndexerState = null)
{
    public bool Reindexed => string.Equals(SearchIndexerState, "Executed", StringComparison.OrdinalIgnoreCase);
}

public interface ICuratorEpisodeLanguageClient
{
    bool HasToken { get; }

    /// <summary>
    /// Sends only <c>lang</c> to <c>PATCH episode/{podcastId}/{episodeId}</c>. Accepted on 202, not accepted on a
    /// 4xx refusal. Any other answer, a 408 included, throws <see cref="HttpRequestException"/>: the write may still land.
    /// </summary>
    Task<LanguageWriteResult> SetLanguage(
        Uri api, Guid podcastId, Guid episodeId, string? language, CancellationToken cancellationToken);
}

/// <summary>
/// The curator route, so search is re-indexed as for any curator edit. The token is <see cref="CuratorOptions"/>
/// (the <c>curator:token</c> user secret), never an argument, and is never printed.
/// </summary>
public class CuratorEpisodeLanguageClient(HttpClient httpClient, IOptions<CuratorOptions> options)
    : ICuratorEpisodeLanguageClient
{
    private string? Token => options.Value.Token;

    public bool HasToken => !string.IsNullOrWhiteSpace(Token);

    public async Task<LanguageWriteResult> SetLanguage(
        Uri api, Guid podcastId, Guid episodeId, string? language, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Patch, new Uri(api, $"episode/{podcastId}/{episodeId}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        // "" is the route's way to say English (stored null).
        request.Content = JsonContent.Create(new Dictionary<string, string> { ["lang"] = language ?? string.Empty });
        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Accepted)
        {
            return new LanguageWriteResult(true, (int)response.StatusCode, await IndexerState(response, cancellationToken));
        }

        if ((int)response.StatusCode is >= 400 and < 500 && response.StatusCode != HttpStatusCode.RequestTimeout)
        {
            return new LanguageWriteResult(false, (int)response.StatusCode);
        }

        throw new HttpRequestException(
            $"The route answered {(int)response.StatusCode}.", null, response.StatusCode);
    }

    /// <summary>Null when the body does not say: the write is accepted whether or not the body can be read.</summary>
    private static async Task<string?> IndexerState(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            return body.RootElement.ValueKind == JsonValueKind.Object &&
                   body.RootElement.TryGetProperty("searchIndexerState", out var state) &&
                   state.ValueKind == JsonValueKind.String
                ? state.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
