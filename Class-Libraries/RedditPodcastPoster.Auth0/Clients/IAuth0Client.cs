namespace RedditPodcastPoster.Auth0.Clients;

public interface IAuth0Client
{
    /// <summary>The M2M token, cached process-wide until 60 seconds before it expires.</summary>
    Task<string> GetClientToken();

    /// <summary>
    /// Drops the cached token if it is still <paramref name="rejectedToken"/> (after a 401), so the next call mints a
    /// fresh one; a newer token minted meanwhile is kept.
    /// </summary>
    void InvalidateClientToken(string rejectedToken);
}
