namespace RedditPodcastPoster.Models.Podcasts;

/// <summary>
/// Marks a <see cref="StreamingService"/> whose links are recognised, stored and search-encoded,
/// but which has no submit/prepare/scrape path. The service is in the catalog
/// and excluded from the streaming-submit contract.
/// </summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class StreamingServiceLinkOnlyAttribute(string reason) : Attribute
{
    public string Reason { get; } = reason;
}
