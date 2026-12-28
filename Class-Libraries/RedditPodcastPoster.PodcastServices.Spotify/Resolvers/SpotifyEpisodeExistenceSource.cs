using RedditPodcastPoster.EpisodeLookup;
using RedditPodcastPoster.EpisodeLookup.Existence;
using RedditPodcastPoster.PodcastServices.Abstractions.Exceptions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.Spotify.Client;
using SpotifyAPI.Web;

namespace RedditPodcastPoster.PodcastServices.Spotify.Resolvers;

/// <summary>
/// <c>GET /episodes/{id}</c> in the app's market, and nothing else: unlike
/// <see cref="SpotifyEpisodeResolver"/>, a miss never falls through to the show walk or a title search.
/// </summary>
public sealed class SpotifyEpisodeExistenceSource(ISpotifyClientWrapper spotifyClient) : ICatalogueExistenceSource
{
    public string Platform => CataloguePlatforms.Spotify;

    public async Task<CatalogueExistenceResult> Exists(string episodeId, CancellationToken cancellationToken)
    {
        var context = new IndexingContext();
        try
        {
            var episode = await spotifyClient.GetFullEpisode(
                episodeId, new EpisodeRequest { Market = Market.CountryCode }, context, cancellationToken);
            if (episode is not null)
            {
                return new CatalogueExistenceResult(CatalogueExistence.Found);
            }

            return context.SkipSpotifyUrlResolving
                ? new CatalogueExistenceResult(CatalogueExistence.RateLimited, "too many requests")
                : new CatalogueExistenceResult(CatalogueExistence.Error, "request failed");
        }
        catch (EpisodeNotFoundException)
        {
            return new CatalogueExistenceResult(
                CatalogueExistence.NotFound, $"not found in market {Market.CountryCode}");
        }
    }
}
