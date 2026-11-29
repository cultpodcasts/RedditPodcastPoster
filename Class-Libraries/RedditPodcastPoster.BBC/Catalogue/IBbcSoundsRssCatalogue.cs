namespace RedditPodcastPoster.BBC.Catalogue;

public interface IBbcSoundsRssCatalogue
{
    /// <summary>
    /// Fetches and parses the BBC podcasts RSS for a brand/programme PID.
    /// Returns null when the feed is missing (404) or unreadable — callers skip enrichment.
    /// </summary>
    Task<IReadOnlyList<BbcSoundsRssItem>?> GetItemsAsync(string brandPid, CancellationToken cancellationToken = default);
}
