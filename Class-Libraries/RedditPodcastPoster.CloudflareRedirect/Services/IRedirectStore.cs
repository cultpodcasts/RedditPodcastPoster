namespace RedditPodcastPoster.CloudflareRedirect.Services;

/// <summary>The website's redirects. A failed call throws: it is never an empty list or a silent success.</summary>
public interface IRedirectStore
{
    Task<IReadOnlyDictionary<string, string>> ReadAll();

    Task Write(IReadOnlyDictionary<string, string> redirects);
}
