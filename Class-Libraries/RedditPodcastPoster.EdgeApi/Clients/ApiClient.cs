using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Auth0.Clients;
using RedditPodcastPoster.EdgeApi.Configuration;
using RedditPodcastPoster.EdgeApi.Identity;
using RedditPodcastPoster.PodcastServices.Abstractions.Heroes;

namespace RedditPodcastPoster.EdgeApi.Clients;

public class ApiClient(
    HttpClient httpClient,
    IAuth0Client auth0Client,
    IOptions<ApiOptions> apiOptions,
    IApiWorkerIdentityToken identityToken,
    ILogger<ApiClient> logger) : IApiClient
{
    private readonly ApiOptions _apiOptions = apiOptions.Value;

    public async Task AppendHeroEpisodes(IReadOnlyList<Guid> episodeIds, CancellationToken cancellationToken = default)
    {
        if (episodeIds.Count == 0)
        {
            return;
        }

        var token = await GetToken(cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_apiOptions.Endpoint, "hero-curation/episodes"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = JsonContent.Create(new AppendHeroEpisodesRequest
        {
            EpisodeIds = episodeIds.ToArray()
        });

        var episodeIdList = string.Join(',', episodeIds);
        var response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            InvalidateTokenOnUnauthorized(response.StatusCode, token);

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (CloudflareChallengeResponse.LooksLikeBotChallenge(response.StatusCode, body))
            {
                var truncatedBody = CloudflareChallengeResponse.TruncateBody(body);
                var challengeException = CloudflareChallengeResponse.CreateException(response.StatusCode, body);
                logger.LogError(
                    challengeException,
                    "Hero auto-promote: AppendHeroEpisodes blocked by Cloudflare bot-mode challenge. Status={StatusCode}. EpisodeIds: {EpisodeIds}. Body: {Body}",
                    response.StatusCode,
                    episodeIdList,
                    truncatedBody);
                throw challengeException;
            }

            logger.LogError(
                "Hero auto-promote: AppendHeroEpisodes failed with status {StatusCode}. EpisodeIds: {EpisodeIds}. Body: {Body}",
                response.StatusCode,
                episodeIdList,
                body);
            response.EnsureSuccessStatusCode();
            return;
        }

        logger.LogInformation(
            "Hero auto-promote: AppendHeroEpisodes succeeded for {Count} episode(s). EpisodeIds: {EpisodeIds}.",
            episodeIds.Count,
            episodeIdList);
    }

    public async Task<IReadOnlyList<Guid>> GetHeroEpisodeIds(CancellationToken cancellationToken = default)
    {
        var token = await GetToken(cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_apiOptions.Endpoint, "hero-curation/episodes"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            // The Worker route may not be deployed yet (cultpodcasts/Api#428): that is "no heroes", not a failure.
            logger.LogInformation("Hero list read: hero-curation/episodes not found; treating as no heroes.");
            return [];
        }

        if (!response.IsSuccessStatusCode)
        {
            InvalidateTokenOnUnauthorized(response.StatusCode, token);
            response.EnsureSuccessStatusCode();
        }

        var body = await response.Content.ReadFromJsonAsync<HeroEpisodesResponse>(cancellationToken);
        return body?.EpisodeIds ?? [];
    }

    /// <summary>
    /// An Entra token where the host has one: the Functions' managed identity when entra:Scope is set (#1918), or a
    /// console developer's Azure CLI sign-in (#2023). Otherwise Auth0.
    /// </summary>
    private Task<string> GetToken(CancellationToken cancellationToken) =>
        identityToken.IsEnabled
            ? identityToken.GetToken(cancellationToken)
            // The mint takes no token: stop waiting at the caller's limit; the mint carries on and fills the cache.
            : auth0Client.GetClientToken().WaitAsync(cancellationToken);

    private void InvalidateTokenOnUnauthorized(HttpStatusCode statusCode, string rejectedToken)
    {
        if (statusCode == HttpStatusCode.Unauthorized && !identityToken.IsEnabled)
        {
            // The cached M2M token was rejected (rotated secret, rebuilt client): the next call mints a fresh one.
            auth0Client.InvalidateClientToken(rejectedToken);
        }
    }

    private sealed class AppendHeroEpisodesRequest
    {
        [JsonPropertyName("episodeIds")]
        public Guid[] EpisodeIds { get; init; } = [];
    }

    private sealed class HeroEpisodesResponse
    {
        [JsonPropertyName("episodeIds")]
        public Guid[] EpisodeIds { get; init; } = [];
    }
}
