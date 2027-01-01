using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Spotify.Models;
using RedditPodcastPoster.PodcastServices.Spotify.Providers;
using RedditPodcastPoster.PodcastServices.Abstractions.Handlers;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;

namespace RedditPodcastPoster.PodcastServices.Spotify;

public class SpotifyEpisodeRetrievalHandler(
    ISpotifyEpisodeProvider spotifyEpisodeProvider,
    ILogger<SpotifyEpisodeRetrievalHandler> logger
) : ISpotifyEpisodeRetrievalHandler
{
    public async Task<EpisodeRetrievalHandlerResponse> GetEpisodes(PodcastBase podcast, IndexingContext indexingContext)
    {
        var handled = false;

        IList<Episode> newEpisodes = new List<Episode>();
        if (!string.IsNullOrWhiteSpace(podcast.SpotifyId))
        {
            var getEpisodesRequest = new GetEpisodesRequest(new SpotifyPodcastId(podcast.SpotifyId),
                podcast.SpotifyMarket,
                podcast.HasExpensiveSpotifyEpisodesQuery());
            var getEpisodesResult = await spotifyEpisodeProvider.GetEpisodes(getEpisodesRequest, indexingContext);
            if (getEpisodesResult.Results != null && getEpisodesResult.Results.Any())
            {
                newEpisodes = getEpisodesResult.Results;
            }

            if (getEpisodesResult.ExpensiveQueryFound.HasValue)
            {
                SpotifyExpensiveQueryFlag.Apply(
                    podcast,
                    getEpisodesResult.ExpensiveQueryFound,
                    SpotifyExpensiveQueryFlag.MinimumOrderSampleSize,
                    logger);
            }

            if (!indexingContext.SkipSpotifyUrlResolving)
            {
                handled = true;
            }
        }

        return new EpisodeRetrievalHandlerResponse(newEpisodes, handled);
    }
}
