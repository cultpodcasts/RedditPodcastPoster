using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.CloudflareRedirect.Services;

/// <summary>
/// Lays the recently written redirects over the store's list. The Worker reads KV through a binding, which can lag a
/// write by about a minute; without this the loop guard would miss the redirect just made (#2193).
/// </summary>
public sealed class RecentWritesRedirectStore(
    IRedirectStore store,
    IRecentRedirectStore recent,
    TimeProvider timeProvider,
    ILogger<RecentWritesRedirectStore> logger) : IRedirectStore
{
    /// <summary>Well past KV's propagation time of about a minute.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    public async Task<IReadOnlyDictionary<string, string>> ReadAll()
    {
        // Recent first: a failure of either read fails the whole read.
        var written = await recent.GetSince(timeProvider.GetUtcNow().UtcDateTime - Window);
        var all = new Dictionary<string, string>(await store.ReadAll(), StringComparer.Ordinal);
        foreach (var (key, value) in written)
        {
            all[key] = value;
        }

        return all;
    }

    public async Task Write(IReadOnlyDictionary<string, string> redirects)
    {
        try
        {
            await store.Write(redirects);
        }
        finally
        {
            // Also after a failure: part of a write may have landed (a 502, or a later batch), and an entry that did
            // not land only makes the guard more cautious for the length of the window.
            await Note(redirects);
        }
    }

    private async Task Note(IReadOnlyDictionary<string, string> redirects)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        try
        {
            await recent.Record(redirects, now, now - Window);
        }
        catch (Exception ex)
        {
            // Never turns a written redirect into a failure, nor hides the failure of the write.
            logger.LogError(ex, "Failure noting recently written redirects: {Keys}.",
                string.Join(", ", redirects.Keys));
        }
    }
}
