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
    public async Task<IList<Episode>> GetEpisodes(PodcastBase podcast, IEnumerable<Episode> episodes,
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

        if (newEpisodes != null && newEpisodes.Any(MobileVersionTitle.AppliesTo))
        {
            newEpisodes = RemoveMobileVersions(podcast, newEpisodes, episodes);
        }

        return newEpisodes ?? new List<Episode>();
    }

    // Policy (Jon, 18 Dec 2026; YouTube-only #1910): a YouTube-sourced episode whose title carries the 📱 mobile-version indicator is never indexed. See docs/mobile-version-titles.md.
    // A re-seen 📱 episode that a STORED episode already holds (same service id, or same title) is kept: the caller merges
    // it into the stored one (platform-id fill-in) and it is not added. Nothing stored is ever removed here.
    private IList<Episode> RemoveMobileVersions(PodcastBase podcast, IList<Episode> discovered,
        IEnumerable<Episode> stored)
    {
        var storedEpisodes = stored.ToList();
        var kept = new List<Episode>(discovered.Count);
        foreach (var episode in discovered)
        {
            if (MobileVersionTitle.AppliesTo(episode) && !HeldByStoredEpisode(episode, storedEpisodes))
            {
                // Information, not Warning: a dropped 📱 video is never stored, so it is rediscovered and logged every
                // run for as long as it stays in the discovery window. It is an expected, permanent skip, not a fault.
                logger.LogInformation(
                    "Mobile-version title excluded: podcast '{podcastName}' ({podcastId}), episode title '{episodeTitle}', episode-id {episodeId}.",
                    podcast.Name, podcast.Id, episode.Title, episode.Id);
                continue;
            }

            kept.Add(episode);
        }

        return kept;
    }

    private static bool HeldByStoredEpisode(Episode discovered, IReadOnlyList<Episode> stored)
    {
        var youTubeId = EpisodeServicePresence.YouTubeEpisodeId(discovered);
        var spotifyId = EpisodeServicePresence.SpotifyEpisodeId(discovered);
        var appleId = EpisodeServicePresence.AppleEpisodeId(discovered);
        return stored.Any(existing =>
            (youTubeId != null && youTubeId == EpisodeServicePresence.YouTubeEpisodeId(existing)) ||
            (spotifyId != null && spotifyId == EpisodeServicePresence.SpotifyEpisodeId(existing)) ||
            (appleId != null && appleId == EpisodeServicePresence.AppleEpisodeId(existing)) ||
            string.Equals(existing.Title, discovered.Title, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<(IList<Episode>? NewEpisodes, bool Handled)> RetrieveYouTubeEpisodes(
        PodcastBase podcast,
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
