namespace RedditPodcastPoster.UrlSubmission.Exceptions;

/// <summary>
/// A link that can never be resolved, however often it is retried. <see cref="UserMessage"/> says why in words a
/// submitter can act on. A failure that might pass on a retry is not one of these.
/// </summary>
public interface IUnresolvableLink
{
    string UserMessage { get; }
}

/// <summary>The link is not a kind of link that can be submitted (#2066).</summary>
public class UnsupportedLinkException(string message, string userMessage)
    : ArgumentException(message), IUnresolvableLink
{
    public string UserMessage { get; } = userMessage;
}

/// <summary>The platform answered, and has nothing at this link (#2066).</summary>
public class LinkTargetNotFoundException(string message, string userMessage)
    : InvalidOperationException(message), IUnresolvableLink
{
    public string UserMessage { get; } = userMessage;
}
