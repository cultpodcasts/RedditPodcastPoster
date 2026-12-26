using System.Net;
using System.Text.Json;
using RedditPodcastPoster.DependencyInjection;
using RedditPodcastPoster.EpisodeLookup;
using RedditPodcastPoster.EpisodeLookup.Existence;

namespace RedditPodcastPoster.PodcastServices.Apple.Resolvers;

/// <summary>
/// An amp-api request for the episode id: the US storefront, as the other Apple lookups, and the GB storefront when the
/// US one has no such episode, so an episode offered only there is not read as removed. It does not use
/// <c>ApplePodcastService.GetEpisode</c>, which answers null for a missing episode and a failed request alike.
/// </summary>
public sealed class AppleEpisodeExistenceSource(IAsyncInstance<HttpClient> httpClientProvider)
    : ICatalogueExistenceSource
{
    public string Platform => CataloguePlatforms.Apple;

    public async Task<CatalogueExistenceResult> Exists(string episodeId, CancellationToken cancellationToken)
    {
        var httpClient = await httpClientProvider.GetAsync(cancellationToken);
        return await Ask(httpClient, "us", episodeId, cancellationToken) ??
               await Ask(httpClient, "gb", episodeId, cancellationToken) ??
               new CatalogueExistenceResult(CatalogueExistence.NotFound, "404 in the US and GB storefronts");
    }

    /// <summary>Null when the storefront has no such episode.</summary>
    private static async Task<CatalogueExistenceResult?> Ask(
        HttpClient httpClient,
        string storefront,
        string episodeId,
        CancellationToken cancellationToken)
    {
        using var response = await httpClient.GetAsync(
            $"/v1/catalog/{storefront}/podcast-episodes/{Uri.EscapeDataString(episodeId)}", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return new CatalogueExistenceResult(CatalogueExistence.RateLimited, "too many requests");
        }

        if (!response.IsSuccessStatusCode)
        {
            return new CatalogueExistenceResult(CatalogueExistence.Error, $"status {(int)response.StatusCode}");
        }

        try
        {
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            return body.RootElement.TryGetProperty("data", out var data) &&
                   data.ValueKind == JsonValueKind.Array && data.GetArrayLength() > 0
                ? new CatalogueExistenceResult(CatalogueExistence.Found)
                : new CatalogueExistenceResult(CatalogueExistence.Error, "no episode in the answer");
        }
        catch (JsonException)
        {
            return new CatalogueExistenceResult(CatalogueExistence.Error, "unreadable answer");
        }
    }
}
