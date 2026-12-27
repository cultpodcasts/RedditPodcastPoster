using System.Collections.Concurrent;

namespace RedditPodcastPoster.Auth0.Clients;

/// <summary>
/// Singleton token cache: reuses a token until its expiry minus a 60 second skew. The token is never logged.
/// Slots are keyed by the client (domain, audience, client id), so the Edge client is expected to be one per
/// process, and a second client with different options can never share its token.
/// </summary>
/// <remarks>
/// Expiry is anchored on the clock after the mint returns, so it is later than Auth0's real expiry by the
/// request latency; the 60 second skew absorbs that. A token with <c>expires_in</c> of 60 seconds or less is
/// therefore never served from the cache (the pre-fix behaviour of one mint per call).
/// <see cref="IAuth0ClientTokenCache.GetOrMint"/> takes no cancellation token, as
/// <c>IAuth0Client.GetClientToken</c> has none; a caller queued behind a mint waits for it.
/// </remarks>
public sealed class Auth0ClientTokenCache(TimeProvider timeProvider) : IAuth0ClientTokenCache
{
    public static readonly TimeSpan ExpirySkew = TimeSpan.FromSeconds(60);
    private readonly ConcurrentDictionary<string, Slot> _slots = new();

    public async Task<string> GetOrMint(string key, Func<Task<MintedAuth0Token>> mint)
    {
        var slot = _slots.GetOrAdd(key, _ => new Slot());
        if (TryFresh(slot, out var token))
        {
            return token;
        }

        await slot.Gate.WaitAsync();
        try
        {
            if (TryFresh(slot, out token))
            {
                return token;
            }

            var minted = await mint();
            slot.Token = new CachedToken(
                minted.AccessToken,
                timeProvider.GetUtcNow().AddSeconds(Math.Max(0, minted.ExpiresInSeconds)));
            return minted.AccessToken;
        }
        finally
        {
            slot.Gate.Release();
        }
    }

    public void Invalidate(string key, string rejectedToken)
    {
        if (_slots.TryGetValue(key, out var slot))
        {
            // Only clear the token that was rejected: a newer one minted by another caller stays.
            lock (slot)
            {
                if (slot.Token is { } cached && cached.Token == rejectedToken)
                {
                    slot.Token = null;
                }
            }
        }
    }

    private bool TryFresh(Slot slot, out string token)
    {
        if (slot.Token is { } cached && cached.ExpiresAt - ExpirySkew > timeProvider.GetUtcNow())
        {
            token = cached.Token;
            return true;
        }

        token = string.Empty;
        return false;
    }

    private sealed class Slot
    {
        private CachedToken? _token;
        public SemaphoreSlim Gate { get; } = new(1, 1);

        public CachedToken? Token
        {
            get => Volatile.Read(ref _token);
            set => Volatile.Write(ref _token, value);
        }
    }

    private sealed record CachedToken(string Token, DateTimeOffset ExpiresAt);
}
