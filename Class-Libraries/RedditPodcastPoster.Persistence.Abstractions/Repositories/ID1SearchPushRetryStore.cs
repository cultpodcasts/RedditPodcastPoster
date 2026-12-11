using RedditPodcastPoster.Models.Search;

namespace RedditPodcastPoster.Persistence.Abstractions.Repositories;

/// <summary>Reads, saves and deletes the <see cref="D1SearchPushRetry"/> items (#1709), one per failed D1 push.</summary>
public interface ID1SearchPushRetryStore
{
    /// <param name="operation">The operation name, <c>Upsert</c> or <c>Delete</c>.</param>
    /// <returns>The queued push, or null when none is queued for that operation and document.</returns>
    Task<D1SearchPushRetry?> GetAsync(string operation, string documentId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes the queued push, conditional on its <see cref="D1SearchPushRetry.ETag"/> (#1715): a new item (no ETag) is
    /// created, an existing one is replaced only if its ETag still matches the one it was read with.
    /// </summary>
    /// <returns>True when written; false when another writer changed or created the item first (the caller re-reads).</returns>
    Task<bool> SaveAsync(D1SearchPushRetry record, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes the queued push only if its ETag still matches the one it was read with (#1715), so a push re-queued by
    /// a later failure (a new ETag) is kept. A missing item counts as removed.
    /// </summary>
    /// <returns>True when removed or already gone; false when the item changed since it was read and was kept.</returns>
    Task<bool> DeleteIfUnchangedAsync(D1SearchPushRetry record, CancellationToken cancellationToken = default);

    /// <summary>
    /// At most <paramref name="maxCount"/> pending pushes whose next attempt time is at or before
    /// <paramref name="nowUtc"/>, oldest next attempt first. The query is bounded in the store, so the queue is never
    /// read whole.
    /// </summary>
    Task<IReadOnlyList<D1SearchPushRetry>> ListDueAsync(DateTime nowUtc, int maxCount, CancellationToken cancellationToken = default);

    /// <summary>The number of queued pushes with the given status.</summary>
    Task<int> CountAsync(D1SearchPushRetryStatus status, CancellationToken cancellationToken = default);

    /// <summary>Pending pushes whose first failure is at or before <paramref name="cutoffUtc"/>, at most <paramref name="maxCount"/>.</summary>
    Task<IReadOnlyList<D1SearchPushRetry>> ListPendingFailedBeforeAsync(DateTime cutoffUtc, int maxCount, CancellationToken cancellationToken = default);

    /// <summary>
    /// Abandoned pushes whose last failure (the one that abandoned them) is at or before <paramref name="cutoffUtc"/>,
    /// oldest first, at most <paramref name="maxCount"/> (#1711). Bounded like the other queue reads.
    /// </summary>
    Task<IReadOnlyList<D1SearchPushRetry>> ListAbandonedFailedBeforeAsync(DateTime cutoffUtc, int maxCount, CancellationToken cancellationToken = default);
}
