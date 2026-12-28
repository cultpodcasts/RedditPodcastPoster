using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.EdgeApi.Configuration;
using RedditPodcastPoster.EdgeApi.Identity;

namespace RedditPodcastPoster.CloudflareRedirect.Services;

/// <summary>
/// The api Worker's <c>private/redirects</c> (cultpodcasts/Api#541), used instead of <c>api.cloudflare.com</c>, which
/// sometimes blocked the Functions (#2193). It takes only the Functions' managed identity token: there is no Auth0
/// fallback.
/// </summary>
public sealed class ApiWorkerRedirectStore(
    HttpClient httpClient,
    IOptions<ApiOptions> apiOptions,
    IApiWorkerIdentityToken identityToken,
    ILogger<ApiWorkerRedirectStore> logger) : IRedirectStore
{
    /// <summary>The most redirects the Worker takes in one write.</summary>
    public const int MaxWritesPerRequest = 500;

    private const string Route = "private/redirects";
    private const int LoggedBodyLength = 300;

    public async Task<IReadOnlyDictionary<string, string>> ReadAll()
    {
        using var response = await Send(HttpMethod.Get, null, HttpStatusCode.OK, "read");
        var body = await response.Content.ReadFromJsonAsync<Redirects>()
                   ?? throw new JsonException("The redirect list response is empty.");
        return body.Items.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
    }

    public async Task Write(IReadOnlyDictionary<string, string> redirects)
    {
        foreach (var batch in redirects.Chunk(MaxWritesPerRequest))
        {
            var content = JsonContent.Create(new Redirects
                { Items = batch.Select(x => new Redirect { Key = x.Key, Value = x.Value }).ToArray() });
            using var response = await Send(HttpMethod.Put, content, HttpStatusCode.Accepted, "write");
        }
    }

    private async Task<HttpResponseMessage> Send(
        HttpMethod method, HttpContent? content, HttpStatusCode expected, string operation)
    {
        if (!identityToken.IsEnabled)
        {
            throw new InvalidOperationException(
                "Redirects need the managed identity: entra:Scope is not an api:// scope.");
        }

        using var request = new HttpRequestMessage(method, new Uri(apiOptions.Value.Endpoint, Route));
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", await identityToken.GetToken(CancellationToken.None));
        request.Content = content;
        var response = await httpClient.SendAsync(request);
        if (response.StatusCode == expected)
        {
            return response;
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync();
            logger.LogError(
                "Redirect {Operation} unsuccessful. Status-code: {ResultStatusCode}. Response-body '{ResponseBody}'.",
                operation, response.StatusCode,
                body.Length <= LoggedBodyLength ? body : $"{body[..LoggedBodyLength]}... ({body.Length} characters)");
            throw new HttpRequestException(
                $"Redirect {operation} failed with status {(int) response.StatusCode} ({response.StatusCode}).",
                null,
                response.StatusCode);
        }
    }

    private sealed class Redirects
    {
        /// <summary>Required: a response without it must not read as "no redirects".</summary>
        [JsonPropertyName("redirects")]
        public required Redirect[] Items { get; init; }
    }

    private sealed class Redirect
    {
        [JsonPropertyName("key")] public required string Key { get; init; }
        [JsonPropertyName("value")] public required string Value { get; init; }
    }
}
