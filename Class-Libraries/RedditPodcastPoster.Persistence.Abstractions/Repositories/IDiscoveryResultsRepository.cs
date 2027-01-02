using RedditPodcastPoster.Models.Discovery;

namespace RedditPodcastPoster.Persistence.Abstractions.Repositories;

public interface IDiscoveryResultsRepository : IRepository<DiscoveryResultsDocument>
{
    IAsyncEnumerable<DiscoveryResultsDocument> GetAllUnprocessed();
    IAsyncEnumerable<DiscoveryResultsDocument> GetAllPendingSupervisor();

    /// <summary>The reports holding any of these result ids, in one query (#2333).</summary>
    IAsyncEnumerable<DiscoveryResultsDocument> GetByResultIds(IReadOnlyCollection<Guid> resultIds);
    Task SetProcessed(IEnumerable<Guid> ids);

    /// <summary>
    /// Optimistically moves a report from <paramref name="from"/> to <paramref name="to"/> (ETag-guarded).
    /// Returns false when the report is missing, not in <paramref name="from"/>, or changed concurrently.
    /// </summary>
    Task<bool> TryTransitionState(Guid documentId, DiscoveryResultsDocumentState from,
        DiscoveryResultsDocumentState to, CancellationToken cancellationToken = default);

    /// <summary>
    /// Applies <paramref name="change"/> to the report as it is stored now and writes it back ETag-guarded, re-reading
    /// after a concurrent change, so a state transition made meanwhile is never overwritten. The change may run more
    /// than once. Returns false when the report is missing or keeps changing.
    /// </summary>
    Task<bool> TryUpdate(Guid documentId, Action<DiscoveryResultsDocument> change,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Ids of <c>Unprocessed</c> reports with no <c>overdueAlertedAt</c> whose Cosmos save time (<c>_ts</c>) is at or
    /// before <paramref name="savedAtOrBeforeUtc"/> and at or after <paramref name="savedAtOrAfterUtc"/>.
    /// Projection only: never reads the report's result arrays.
    /// </summary>
    Task<IReadOnlyList<Guid>> GetOverdueUnprocessedIds(DateTime savedAtOrBeforeUtc, DateTime savedAtOrAfterUtc,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Claims the overdue alert for a report: sets <c>overdueAlertedAt</c> by an ETag-guarded write, only while the
    /// report is still <c>Unprocessed</c> with no marker. Exactly one caller wins a race; false otherwise.
    /// </summary>
    Task<bool> TryMarkOverdueAlerted(Guid documentId, DateTime alertedAtUtc, CancellationToken cancellationToken = default);

    Task<DiscoveryResultsDocument?> GetById(Guid documentId);
    IAsyncEnumerable<DiscoveryResultsDocument> GetByIds(IEnumerable<Guid> ids);

    /// <summary>
    /// Max <c>discoveryBegan</c> over Discovery documents still in Cosmos (including processed).
    /// </summary>
    Task<DateTime?> GetLatestDiscoveryBegan(CancellationToken cancellationToken = default);
}
