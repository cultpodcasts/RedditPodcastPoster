namespace RedditPodcastPoster.BBC.Clients;

public interface IBBCHttpClient
{
    Task<HttpResponseMessage> GetAsync(Uri url);

    /// <summary>
    /// GET that does not treat HTTP 404 as a client failure (no Error log). Callers that expect an optional
    /// resource (e.g. Sounds brand RSS) own the skip-path Warning.
    /// </summary>
    Task<HttpResponseMessage> GetAllowingNotFoundAsync(Uri url);
}