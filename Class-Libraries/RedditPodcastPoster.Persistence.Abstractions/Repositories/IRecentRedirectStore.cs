namespace RedditPodcastPoster.Persistence.Abstractions.Repositories;

/// <summary>Redirects written recently, held where a read sees a write at once (#2193).</summary>
public interface IRecentRedirectStore
{
    /// <summary>Key to value of the writes made at or after <paramref name="sinceUtc"/>. Throws when unreadable.</summary>
    Task<IReadOnlyDictionary<string, string>> GetSince(DateTime sinceUtc);

    /// <summary>Adds the writes, replacing any of the same key, and drops entries older than <paramref name="sinceUtc"/>.</summary>
    Task Record(IReadOnlyDictionary<string, string> writes, DateTime nowUtc, DateTime sinceUtc);
}
