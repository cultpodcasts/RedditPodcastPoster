using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Search;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.EntitySearchIndexer.D1Search;

/// <summary>What one retry run did, and the queue's state after it (#1709).</summary>
/// <param name="Ran">The writer is active and the queue was read.</param>
/// <param name="Due">Pending pushes whose next attempt time had passed, up to <see cref="D1SearchPushRetryPolicy.MaxRetriesPerRun"/>.</param>
/// <param name="Succeeded">Due pushes confirmed or superseded this run (their items were cleared).</param>
/// <param name="Failed">Due pushes not confirmed this run (their attempt counts were increased).</param>
/// <param name="Pending">Queued pushes awaiting a retry, after the run.</param>
/// <param name="Abandoned">Queued pushes past the max attempts, after the run. Reported once per item at Error when abandoned.</param>
/// <param name="Stale">Pending pushes whose first failure is older than the retry window: the retry job is not keeping up.</param>
/// <param name="Cleared">Abandoned pushes older than <see cref="D1SearchPushRetryPolicy.AbandonedRetention"/> that this run removed from the queue (#1711).</param>
public sealed record D1SearchPushRetryResult(
    bool Ran,
    int Due,
    int Succeeded,
    int Failed,
    int Pending,
    int Abandoned,
    int Stale,
    int Cleared = 0)
{
    public static D1SearchPushRetryResult Inactive { get; } = new(false, 0, 0, 0, 0, 0, 0, 0);
}

public interface ID1SearchPushRetryService
{
    /// <summary>
    /// Re-sends the queued pushes that are due. Each document is decided from its current Cosmos state, not from the
    /// queued operation: an eligible document is upserted, and an excluded or missing one is deleted. A queued item is
    /// cleared when its document's send is confirmed, or when a different send for the same document supersedes it.
    /// An unconfirmed send stays queued with its attempt count and next attempt time updated. Abandoned items older than
    /// <see cref="D1SearchPushRetryPolicy.AbandonedRetention"/> are cleared (one bounded page per run). Never throws for a
    /// D1 failure.
    /// </summary>
    Task<D1SearchPushRetryResult> RetryDue(CancellationToken cancellationToken);
}

/// <remarks>
/// The sends go through the one sync client, which queues each unconfirmed send through
/// <see cref="ID1SearchPushFailureRecorder"/> (the attempt count goes up there). A document that cannot be built is
/// recorded as a failed attempt by this service.
/// </remarks>
public sealed class D1SearchPushRetryService(
    ID1SearchPushRetryStore store,
    ID1SearchCatalogue catalogue,
    ID1SearchSyncClient syncClient,
    ID1SearchPushFailureRecorder failureRecorder,
    ID1SearchIndexWriter writer,
    TimeProvider timeProvider,
    ILogger<D1SearchPushRetryService> logger) : ID1SearchPushRetryService
{
    private const int StaleCountCap = 1000;

    public async Task<D1SearchPushRetryResult> RetryDue(CancellationToken cancellationToken)
    {
        if (!writer.IsActive)
        {
            return D1SearchPushRetryResult.Inactive;
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var due = await store.ListDueAsync(now, D1SearchPushRetryPolicy.MaxRetriesPerRun, cancellationToken);
        var failedSends = new HashSet<(D1SearchSyncOperation Operation, string Id)>();
        var sentOperation = new Dictionary<string, D1SearchSyncOperation>(StringComparer.Ordinal);
        var buildFailedIds = new HashSet<string>(StringComparer.Ordinal);

        var deferred = 0;
        if (due.Count > 0)
        {
            deferred = await Send(due, now, sentOperation, buildFailedIds, failedSends, cancellationToken);
        }

        var succeeded = 0;
        var failed = 0;
        foreach (var record in due)
        {
            if (buildFailedIds.Contains(record.DocumentId))
            {
                failed++;
                continue;
            }

            if (!sentOperation.ContainsKey(record.DocumentId))
            {
                // Not sent: the run stopped before this document's chunk (#1716). Left queued, attempt count unchanged.
                continue;
            }

            var sent = sentOperation[record.DocumentId];
            if (record.Operation == sent.ToString() && failedSends.Contains((sent, record.DocumentId)))
            {
                // Unconfirmed: the sync client has already raised this item's attempt count.
                failed++;
                continue;
            }

            // Confirmed, or superseded by the send decided from current state (which is itself queued if it failed).
            // Conditional on the ETag this run read: an item re-queued by a later failure since then is kept (#1715).
            if (await store.DeleteIfUnchangedAsync(record, cancellationToken))
            {
                succeeded++;
            }
            else
            {
                logger.LogInformation(
                    "D1 search push retry: {Operation} for document {DocumentId} was re-queued during this run; " +
                    "the new queued push is kept for the next run.",
                    record.Operation, record.DocumentId);
            }
        }

        if (deferred > 0)
        {
            logger.LogWarning(
                "D1 search push retry: the writer failed most of a batch; {Deferred} due pushes were not sent this run " +
                "and stay queued for the next run.",
                deferred);
        }

        var cleared = await ClearExpiredAbandoned(now, cancellationToken);

        var pending = await store.CountAsync(D1SearchPushRetryStatus.Pending, cancellationToken);
        var abandoned = await store.CountAsync(D1SearchPushRetryStatus.Abandoned, cancellationToken);
        var stale = (await store.ListPendingFailedBeforeAsync(
            now - D1SearchPushRetryPolicy.RetryWindow, StaleCountCap, cancellationToken)).Count;

        logger.LogInformation(
            "D1 search push retry: due {Due}, succeeded {Succeeded}, failed {Failed}, cleared {Cleared}; queued pending {Pending}, " +
            "abandoned {Abandoned}, stale {Stale}.",
            due.Count, succeeded, failed, cleared, pending, abandoned, stale);

        return new D1SearchPushRetryResult(true, due.Count, succeeded, failed, pending, abandoned, stale, cleared);
    }

    /// <summary>
    /// Removes the abandoned pushes whose last failure is older than <see cref="D1SearchPushRetryPolicy.AbandonedRetention"/>
    /// (#1711). One bounded page per run: the rest are cleared by later hourly runs. Only abandoned items are ever removed
    /// here; a pending item, or an abandoned one inside the retention, is kept.
    /// </summary>
    private async Task<int> ClearExpiredAbandoned(DateTime now, CancellationToken cancellationToken)
    {
        var cutoff = now - D1SearchPushRetryPolicy.AbandonedRetention;
        var expired = await store.ListAbandonedFailedBeforeAsync(
            cutoff, D1SearchPushRetryPolicy.MaxAbandonedClearedPerRun, cancellationToken);

        var cleared = 0;
        foreach (var record in expired)
        {
            if (record.Status != D1SearchPushRetryStatus.Abandoned || record.LastFailedUtc > cutoff)
            {
                continue;
            }

            try
            {
                // ETag-conditional (#1715): a record rewritten since it was read is left for a later run.
                if (await store.DeleteIfUnchangedAsync(record, cancellationToken))
                {
                    cleared++;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // One failed delete must not stop the rest of the page: the item stays queued and is retried next run.
                logger.LogWarning(ex,
                    "D1 search push retry: could not clear abandoned {Operation} for document {DocumentId}; it will be retried by a later run.",
                    record.Operation, record.DocumentId);
            }
        }

        return cleared;
    }

    /// <summary>
    /// Decides each due document from its current catalogue state and sends it. Fills <paramref name="sentOperation"/>
    /// with the operation decided for each id, <paramref name="failedSends"/> with the sends not confirmed, and
    /// <paramref name="buildFailedIds"/> with the ids that could not be built (recorded here as failed attempts).
    /// </summary>
    /// <summary>
    /// Sends the due documents in chunks of <see cref="D1SearchPushRetryPolicy.SendChunkSize"/>. After a chunk where more
    /// than half of its sends fail, the run stops and the rest are not sent (#1716). Returns how many due documents were
    /// not sent, so the caller leaves them queued untouched.
    /// </summary>
    private async Task<int> Send(
        IReadOnlyList<D1SearchPushRetry> due,
        DateTime now,
        Dictionary<string, D1SearchSyncOperation> sentOperation,
        HashSet<string> buildFailedIds,
        HashSet<(D1SearchSyncOperation Operation, string Id)> failedSends,
        CancellationToken cancellationToken)
    {
        var ids = due.Select(r => r.DocumentId).Distinct(StringComparer.Ordinal).ToArray();
        for (var offset = 0; offset < ids.Length; offset += D1SearchPushRetryPolicy.SendChunkSize)
        {
            var chunk = ids.Skip(offset).Take(D1SearchPushRetryPolicy.SendChunkSize).ToArray();
            var failedBefore = failedSends.Count;
            var attempted = await SendChunk(chunk, due, now, sentOperation, buildFailedIds, failedSends, cancellationToken);
            var failed = failedSends.Count - failedBefore;
            if (attempted > 0 && failed * 2 > attempted)
            {
                return ids.Length - offset - chunk.Length;
            }
        }

        return 0;
    }

    /// <summary>Sends one chunk and returns how many documents were sent (build failures are not sends).</summary>
    private async Task<int> SendChunk(
        IReadOnlyCollection<string> ids,
        IReadOnlyList<D1SearchPushRetry> due,
        DateTime now,
        Dictionary<string, D1SearchSyncOperation> sentOperation,
        HashSet<string> buildFailedIds,
        HashSet<(D1SearchSyncOperation Operation, string Id)> failedSends,
        CancellationToken cancellationToken)
    {
        var candidates = new Dictionary<string, D1SearchCandidate>(StringComparer.Ordinal);
        await foreach (var candidate in catalogue.ReadByIds(ids, cancellationToken))
        {
            // The same id can come back twice when a playable changed kind; the one with a document wins.
            if (!candidates.TryGetValue(candidate.Id, out var prior) || prior.Document is null)
            {
                candidates[candidate.Id] = candidate;
            }
        }

        var documents = new List<D1SearchDocument>();
        var deleteIds = new List<string>();
        var buildFailures = new List<D1SearchSyncFailure>();
        foreach (var id in ids)
        {
            candidates.TryGetValue(id, out var candidate);
            if (candidate is { BuildFailed: true })
            {
                buildFailedIds.Add(id);
                foreach (var record in due.Where(r => r.DocumentId == id))
                {
                    buildFailures.Add(new D1SearchSyncFailure(
                        id, Enum.Parse<D1SearchSyncOperation>(record.Operation), 1,
                        "The document could not be built.", now, "BuildFailed"));
                }

                continue;
            }

            if (candidate?.Document is { } document)
            {
                documents.Add(document);
                sentOperation[id] = D1SearchSyncOperation.Upsert;
            }
            else
            {
                // Excluded or gone: the D1 copy must go, as the drip would do.
                deleteIds.Add(id);
                sentOperation[id] = D1SearchSyncOperation.Delete;
            }
        }

        if (buildFailures.Count > 0)
        {
            await failureRecorder.RecordAsync(buildFailures, cancellationToken);
        }

        if (documents.Count > 0)
        {
            var upserts = await syncClient.UpsertDocuments(documents, cancellationToken);
            foreach (var failure in upserts.Failures)
            {
                failedSends.Add((failure.Operation, failure.Id));
            }
        }

        if (deleteIds.Count > 0)
        {
            var deletes = await syncClient.DeleteDocuments(deleteIds, cancellationToken);
            foreach (var failure in deletes.Failures)
            {
                failedSends.Add((failure.Operation, failure.Id));
            }
        }

        return documents.Count + deleteIds.Count;
    }
}
