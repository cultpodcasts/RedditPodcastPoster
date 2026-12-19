namespace RedditPodcastPoster.Auth0.Clients;

/// <summary>
/// Singleton token cache: reuses the token until its expiry minus a 60 second skew. The token is never logged.
/// </summary>
public sealed class Auth0ClientTokenCache(TimeProvider timeProvider) : IAuth0ClientTokenCache
{
    public static readonly TimeSpan ExpirySkew = TimeSpan.FromSeconds(60);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile CachedToken? _token;

    public async Task<string> GetOrMint(Func<Task<MintedAuth0Token>> mint)
    {
        if (TryFresh(out var token))
        {
            return token;
        }

        await _gate.WaitAsync();
        try
        {
            if (TryFresh(out token))
            {
                return token;
            }

            var minted = await mint();
            _token = new CachedToken(
                minted.AccessToken,
                timeProvider.GetUtcNow().AddSeconds(Math.Max(0, minted.ExpiresInSeconds)));
            return minted.AccessToken;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Invalidate() => _token = null;

    private bool TryFresh(out string token)
    {
        if (_token is { } cached && cached.ExpiresAt - ExpirySkew > timeProvider.GetUtcNow())
        {
            token = cached.Token;
            return true;
        }

        token = string.Empty;
        return false;
    }

    private sealed record CachedToken(string Token, DateTimeOffset ExpiresAt);
}
