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

    /// <summary>
    /// Only writes the store accepted are noted. An unconfirmed one must not show in <see cref="ReadAll"/>: a re-sent
    /// move would take the redirect as already repointed, write nothing and go on to delete the old rows. Written in
    /// the store's batches so that the batches before a failed one are noted. Part of a failed batch may still have
    /// landed; it is not noted, so for about a minute it can be missed, and writing it again is safe.
    /// </summary>
    public async Task Write(IReadOnlyDictionary<string, string> redirects)
    {
        foreach (var batch in redirects.Chunk(ApiWorkerRedirectStore.MaxWritesPerRequest))
        {
            var written = batch.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
            await store.Write(written);
            await Note(written);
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
            // The redirects are written; failing now would report them as not written.
            logger.LogError(ex, "Failure noting recently written redirects: {Keys}.",
                string.Join(", ", redirects.Keys));
        }
    }
}
