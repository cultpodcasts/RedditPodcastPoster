namespace RedditPodcastPoster.Auth0.Clients;

public interface IAuth0Client
{
    /// <summary>The M2M token, cached process-wide until 60 seconds before it expires.</summary>
    Task<string> GetClientToken();

    /// <summary>Drops the cached token so the next call mints a fresh one (after a 401).</summary>
    void InvalidateClientToken();
}
