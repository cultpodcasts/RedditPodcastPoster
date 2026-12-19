namespace RedditPodcastPoster.Auth0.Clients;

/// <summary>
/// Process-wide cache of the Edge client's Auth0 M2M access token. Auth0 meters every client-credentials
/// grant against a monthly cap, so one token serves every call until shortly before it expires.
/// </summary>
public interface IAuth0ClientTokenCache
{
    /// <summary>
    /// Returns the cached token while it is fresh, otherwise mints one with <paramref name="mint"/>
    /// (single-flight: concurrent callers share one mint). A failed mint is not cached.
    /// </summary>
    Task<string> GetOrMint(Func<Task<MintedAuth0Token>> mint);

    /// <summary>Drops the cached token (after a 401 from the downstream API).</summary>
    void Invalidate();
}

/// <summary>A freshly minted token and its lifetime in seconds (Auth0 <c>expires_in</c>).</summary>
public sealed record MintedAuth0Token(string AccessToken, long ExpiresInSeconds);
