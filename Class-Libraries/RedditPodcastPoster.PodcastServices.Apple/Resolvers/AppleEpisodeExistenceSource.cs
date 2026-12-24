using System.Net;
using System.Text.Json;
using RedditPodcastPoster.DependencyInjection;
using RedditPodcastPoster.EpisodeLookup;
using RedditPodcastPoster.EpisodeLookup.Existence;

namespace RedditPodcastPoster.PodcastServices.Apple.Resolvers;

/// <summary>
/// One amp-api request for the episode id (US storefront, as the other Apple lookups). It does not use
/// <c>ApplePodcastService.GetEpisode</c>, which answers null for a missing episode and a failed request alike.
/// </summary>
public sealed class AppleEpisodeExistenceSource(IAsyncInstance<HttpClient> httpClientProvider)
    : ICatalogueExistenceSource
{
    public string Platform => CataloguePlatforms.Apple;

    public async Task<CatalogueExistenceResult> Exists(string episodeId, CancellationToken cancellationToken)
    {
        var httpClient = await httpClientProvider.GetAsync(cancellationToken);
        using var response = await httpClient.GetAsync(
            $"/v1/catalog/us/podcast-episodes/{Uri.EscapeDataString(episodeId)}", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return new CatalogueExistenceResult(CatalogueExistence.NotFound, "404 in the US storefront");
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
