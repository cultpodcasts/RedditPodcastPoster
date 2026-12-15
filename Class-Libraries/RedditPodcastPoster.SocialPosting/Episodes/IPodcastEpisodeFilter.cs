using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.SocialPosting.Episodes;

public interface IPodcastEpisodeFilter
{
    Task<IEnumerable<PodcastEpisode>> GetNewEpisodesReleasedSince(
        IEnumerable<PodcastEpisode> podcastEpisodes,
        DateTime since,
        bool youTubeRefreshed,
        bool spotifyRefreshed);

    Task<IEnumerable<PodcastEpisode>> GetMostRecentUntweetedEpisodes(
        Podcast podcast,
        IEnumerable<Episode> episodes,
        bool youTubeRefreshed,
        bool spotifyRefreshed,
        int numberOfDays);

    Task<IEnumerable<PodcastEpisode>> GetMostRecentUntweetedEpisodes(
        Podcast podcast,
        IEnumerable<Episode> episodes,
        int numberOfDays);

    /// <summary>
    /// As <see cref="GetMostRecentUntweetedEpisodes(Podcast, IEnumerable{Episode}, int)"/> for a TV episode, news
    /// report or film projection (#1674): the same holds and window, but postable with any watch/listen URL rather
    /// than the podcast YouTube/Spotify rule.
    /// </summary>
    Task<IEnumerable<PodcastEpisode>> GetMostRecentUntweetedCataloguePlayables(
        Podcast podcast,
        IEnumerable<Episode> episodes,
        int numberOfDays);

    /// <summary>Bluesky counterpart of <see cref="GetMostRecentUntweetedCataloguePlayables"/>.</summary>
    Task<IEnumerable<PodcastEpisode>> GetMostRecentBlueskyReadyCataloguePlayables(
        Podcast podcast,
        IEnumerable<Episode> episodes,
        int numberOfDays);

    bool IsRecentlyExpiredDelayedPublishing(
        Podcast podcast,
        Episode episode);

    Task<IEnumerable<PodcastEpisode>> GetMostRecentBlueskyReadyEpisodes(
        Podcast podcast,
        IEnumerable<Episode> episodes,
        bool youTubeRefreshed,
        bool spotifyRefreshed,
        int numberOfDays);

    Task<IEnumerable<PodcastEpisode>> GetMostRecentBlueskyReadyEpisodes(
        Podcast podcast,
        IEnumerable<Episode> episodes,
        int numberOfDays);
}
