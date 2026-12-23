namespace RedditPodcastPoster.ContentPublisher.Publishers;

public interface ITvShowLinksPublisher
{
    /// <summary>
    /// Publishes the watch links of every TV show that is not removed to R2 (RPP #1895). Does not throw: a failure is
    /// logged and returns false, so a curator's saved edit is not reported as failed.
    /// </summary>
    Task<bool> PublishTvShowLinks(CancellationToken cancellationToken = default);
}
