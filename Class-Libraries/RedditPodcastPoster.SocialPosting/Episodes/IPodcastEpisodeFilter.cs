using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.SocialPosting.Episodes;

public interface IPodcastEpisodeFilter
{
    Task<IEnumerable<PodcastEpisode>> GetMostRecentUntweetedEpisodes(
        PodcastBase podcast,
        IEnumerable<Episode> episodes,
        bool youTubeRefreshed,
        int numberOfDays);

    Task<IEnumerable<PodcastEpisode>> GetMostRecentUntweetedEpisodes(
        PodcastBase podcast,
        IEnumerable<Episode> episodes,
        int numberOfDays);

    /// <summary>
    /// As <see cref="GetMostRecentUntweetedEpisodes(Podcast, IEnumerable{Episode}, int)"/> for a TV episode, news
    /// report or film projection (#1674): the same holds and window, but postable with any watch/listen URL rather
    /// than the podcast YouTube/Spotify rule.
    /// </summary>
    Task<IEnumerable<PodcastEpisode>> GetMostRecentUntweetedCataloguePlayables(
        PodcastBase podcast,
        IEnumerable<Episode> episodes,
        int numberOfDays);

    /// <summary>Bluesky counterpart of <see cref="GetMostRecentUntweetedCataloguePlayables"/>.</summary>
    Task<IEnumerable<PodcastEpisode>> GetMostRecentBlueskyReadyCataloguePlayables(
        PodcastBase podcast,
        IEnumerable<Episode> episodes,
        int numberOfDays);

    bool IsRecentlyExpiredDelayedPublishing(
        PodcastBase podcast,
        Episode episode);

    Task<IEnumerable<PodcastEpisode>> GetMostRecentBlueskyReadyEpisodes(
        PodcastBase podcast,
        IEnumerable<Episode> episodes,
        bool youTubeRefreshed,
        int numberOfDays);

    Task<IEnumerable<PodcastEpisode>> GetMostRecentBlueskyReadyEpisodes(
        PodcastBase podcast,
        IEnumerable<Episode> episodes,
        int numberOfDays);
}
