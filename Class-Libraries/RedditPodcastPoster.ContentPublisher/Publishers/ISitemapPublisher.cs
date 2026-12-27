namespace RedditPodcastPoster.ContentPublisher.Publishers;

public interface ISitemapPublisher
{
    /// <summary>
    /// Builds the hubs-only sitemap and uploads the index plus chunks to R2 under the sitemap prefix, skipping files whose
    /// content is unchanged and deleting stale chunk files under that prefix. Throws on failure (and when there are no hubs,
    /// so a failed read cannot wipe the live sitemap) so callers (timer) surface an unsuccessful result.
    /// </summary>
    Task PublishSitemap(CancellationToken cancellationToken = default);
}
