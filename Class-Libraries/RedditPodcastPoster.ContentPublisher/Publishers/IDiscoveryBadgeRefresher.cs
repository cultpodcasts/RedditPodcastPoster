namespace RedditPodcastPoster.ContentPublisher.Publishers;

/// <summary>
/// Republishes every badge object from the store (#2261): the first publication after a deploy, and the repair for a
/// publish that failed. Never throws.
/// </summary>
public interface IDiscoveryBadgeRefresher
{
    Task Refresh();
}
