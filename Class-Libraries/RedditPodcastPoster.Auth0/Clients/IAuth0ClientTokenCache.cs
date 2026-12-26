namespace RedditPodcastPoster.Auth0.Clients;

/// <summary>
/// Process-wide cache of Edge Auth0 M2M access tokens. Auth0 meters every client-credentials
/// grant against a monthly cap, so one token serves every call until shortly before it expires.
/// </summary>
public interface IAuth0ClientTokenCache
{
    /// <summary>
    /// Returns the cached token for <paramref name="key"/> (the client's domain, audience and client id)
    /// while it is fresh, otherwise mints one with <paramref name="mint"/>
    /// (single-flight per key: concurrent callers share one mint). A failed mint is not cached.
    /// </summary>
    Task<string> GetOrMint(string key, Func<Task<MintedAuth0Token>> mint);

    /// <summary>
    /// Drops the cached token for <paramref name="key"/> only if it is still <paramref name="rejectedToken"/>
    /// (after a 401). A token another caller has minted since is kept.
    /// </summary>
    void Invalidate(string key, string rejectedToken);
}

/// <summary>A freshly minted token and its lifetime in seconds (Auth0 <c>expires_in</c>).</summary>
public sealed record MintedAuth0Token(string AccessToken, long ExpiresInSeconds);
