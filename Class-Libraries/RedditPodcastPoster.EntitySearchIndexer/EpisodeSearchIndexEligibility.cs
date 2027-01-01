using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.EntitySearchIndexer;

/// <summary>
///     Whether an episode must be absent from Azure Search (delete / skip upload).
/// </summary>
public static class EpisodeSearchIndexEligibility
{
    /// <remarks>
    /// An episode held for curator approval (#1484) is excluded whatever its removed flag says.
    /// A removed parent stays out of public search (#1606); <c>IndexRemoved</c> does not change this
    /// predicate — it only opts the parent back into hourly/on-demand Index so Cosmos stays fresh.
    /// </remarks>
    public static bool ShouldExcludeFromSearch(PodcastBase podcast, Episode episode) =>
        episode.IsRemoved() || episode.IsHeldForApproval() || podcast.IsRemoved();
}
