using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Abstractions.Extensions;
using RedditPodcastPoster.PodcastServices.Abstractions.Handlers;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;

namespace RedditPodcastPoster.Catalogue.Episodes;

public class EpisodeProvider(
    IAppleEpisodeRetrievalHandler appleEpisodeRetrievalHandler,
    IYouTubeEpisodeRetrievalHandler youTubeEpisodeRetrievalHandler,
    ISpotifyEpisodeRetrievalHandler spotifyEpisodeRetrievalHandler,
    IFoundEpisodeFilter foundEpisodeFilter,
    ILogger<EpisodeProvider> logger)
    : IEpisodeProvider

{
    public async Task<IList<Episode>> GetEpisodes(Podcast podcast, IEnumerable<Episode> episodes,
        IndexingContext indexingContext)

    {
        IList<Episode>? newEpisodes = null;
        var handled = false;

        if (!indexingContext.SkipYouTubeUrlResolving && podcast.DependsOnYouTubeForEpisodeDiscovery())
        {
            (newEpisodes, handled) = await RetrieveYouTubeEpisodes(podcast, episodes, indexingContext, newEpisodes);
        }

        if (indexingContext.IndexSpotify && podcast.ReleaseAuthority is null or Service.Spotify &&
            !string.IsNullOrWhiteSpace(podcast.SpotifyId))
        {
            PodcastRunScope.Current.ReportStage("discover-spotify");
            (newEpisodes, handled) = await spotifyEpisodeRetrievalHandler.GetEpisodes(podcast, indexingContext);
            if (handled)
            {
                logger.LogInformation(
                    "Get Episodes for podcast '{podcastName}' handled by '{spotifyEpisodeRetrievalHandlerName}'.",
                    podcast.Name, nameof(ISpotifyEpisodeRetrievalHandler));
            }
        }

        if (!handled && podcast.ReleaseAuthority != Service.YouTube && podcast.AppleId != null)
        {
            PodcastRunScope.Current.ReportStage("discover-apple");
            (newEpisodes, handled) = await appleEpisodeRetrievalHandler.GetEpisodes(podcast, indexingContext);
            if (handled)
            {
                logger.LogInformation(
                    "Get Episodes for podcast '{podcastName}' handled by '{appleEpisodeRetrievalHandlerName}'.",
                    podcast.Name, nameof(IAppleEpisodeRetrievalHandler));
            }
        }

        if (!indexingContext.SkipYouTubeUrlResolving &&
            podcast.HasYouTubeSource() &&
            !podcast.DependsOnYouTubeForEpisodeDiscovery() &&
            podcast.SkipEnrichingFromYouTube is not true)
        {
            (newEpisodes, handled) = await RetrieveYouTubeEpisodes(podcast, episodes, indexingContext, newEpisodes);
        }

        if (!handled)
        {
            logger.LogInformation(
                "Unable to handle podcast with name: '{podcastName}', id: {podcastId}. Spotify-Id: '{podcastSpotifyId}', Apple-Id: '{podcastAppleId}', YouTube-ChannelId: '{podcastYouTubeChannelId}', YouTube-PlayListId: '{podcastYouTubePlaylistId}'. Expensive-Queries? {hasExpensiveSpotifyEpisodesQueryName}= '{HasExpensiveSpotifyEpisodesQuery}', {HasExpensiveYouTubePlaylistQueryName}= '{HasExpensiveYouTubePlaylistQuery}'.",
                podcast.Name, podcast.Id, podcast.SpotifyId, podcast.AppleId, podcast.YouTubeChannelId,
                podcast.YouTubePlaylistId, nameof(podcast.HasExpensiveSpotifyEpisodesQuery),
                podcast.HasExpensiveSpotifyEpisodesQuery(), nameof(podcast.HasExpensiveYouTubePlaylistQuery),
                podcast.HasExpensiveYouTubePlaylistQuery());
        }

        if (newEpisodes != null && newEpisodes.Any() && !podcast.IndexAllEpisodes &&
            !string.IsNullOrWhiteSpace(podcast.EpisodeIncludeTitleRegex))
        {
            newEpisodes = foundEpisodeFilter.ReduceEpisodes(podcast, newEpisodes);
        }

        if (newEpisodes != null && newEpisodes.Any(e => MobileVersionTitle.IsMobileVersion(e.Title)))
        {
            newEpisodes = RemoveMobileVersions(podcast, newEpisodes);
        }

        return newEpisodes ?? new List<Episode>();
    }

    // Policy (Jon, 18 Dec 2026): a title carrying the 📱 mobile-version indicator is never indexed. See docs/mobile-version-titles.md.
    private IList<Episode> RemoveMobileVersions(Podcast podcast, IList<Episode> discovered)
    {
        var kept = new List<Episode>(discovered.Count);
        foreach (var episode in discovered)
        {
            if (MobileVersionTitle.IsMobileVersion(episode.Title))
            {
                logger.LogWarning(
                    "Mobile-version title excluded: podcast '{podcastName}' ({podcastId}), episode title '{episodeTitle}', episode-id {episodeId}.",
                    podcast.Name, podcast.Id, episode.Title, episode.Id);
                continue;
            }

            kept.Add(episode);
        }

        return kept;
    }

    private async Task<(IList<Episode>? NewEpisodes, bool Handled)> RetrieveYouTubeEpisodes(
        Podcast podcast,
        IEnumerable<Episode> episodes,
        IndexingContext indexingContext,
        IList<Episode>? existingEpisodes)

    {
        PodcastRunScope.Current.ReportStage("discover-youtube");
        var (youTubeEpisodes, youTubeHandled) =
            await youTubeEpisodeRetrievalHandler.GetEpisodes(podcast, episodes, indexingContext);
        if (!youTubeHandled)
        {
            return (existingEpisodes, false);
        }

        var newEpisodes = existingEpisodes;
        if (youTubeEpisodes is { Count: > 0 })
        {
            newEpisodes = CombineDiscoveredEpisodes(existingEpisodes, youTubeEpisodes);
        }

        logger.LogInformation(
            "Get Episodes for podcast '{podcastName}' handled by '{youTubeEpisodeRetrievalHandlerName}'.",
            podcast.Name, nameof(IYouTubeEpisodeRetrievalHandler));
        return (newEpisodes, true);
    }

    private static IList<Episode> CombineDiscoveredEpisodes(IList<Episode>? existing, IList<Episode> additional)
    {
        if (existing == null || existing.Count == 0)
        {
            return additional;
        }

        return existing.Concat(additional).ToList();
    }
}
