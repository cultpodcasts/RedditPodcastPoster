using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.UrlSubmission.Services;

/// <summary>A Discovery+ / HBO Max link whose page was found, and the service key it is stored under.</summary>
public sealed record WbdSiblingLink(string ServiceKey, Uri Url);

public interface IWbdSiblingLinkResolver
{
    /// <summary>
    /// The other service's link for a Discovery+ / HBO Max URL, only when its page exists. Null when there is no
    /// sibling, the page is not found, or it could not be checked.
    /// </summary>
    Task<WbdSiblingLink?> Find(StreamingService service, Uri url);
}
