using Microsoft.Extensions.Logging;

namespace RedditPodcastPoster.EntitySearchIndexer.D1Search;

/// <summary>
/// The D1 search sync client for the write paths that push single-playable changes (#1707). It batches to the
/// Worker's request limits, retries each batch with backoff, and records a <see cref="D1SearchSyncFailure"/> for each
/// document that still fails after the last attempt. A D1, network or Auth0 failure is returned as a result, not
/// thrown; only cancellation of the supplied token propagates.
/// </summary>
public interface ID1SearchSyncClient
{
    /// <summary>
    /// Upserts the documents. Batches of at most 100; each batch is retried up to <see cref="D1SearchSyncClient.MaxAttempts"/> times.
    /// Wired: kind transfer and episode reparent. Not wired: drip, reconcile (they keep their own path).
    /// </summary>
    Task<D1SearchSyncResult> UpsertDocuments(IReadOnlyCollection<D1SearchDocument> documents, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes the ids. Batches of at most 1000; each batch is retried up to <see cref="D1SearchSyncClient.MaxAttempts"/> times.
    /// Wired: kind transfer (removed episodes) only.
    /// </summary>
    Task<D1SearchSyncResult> DeleteDocuments(IReadOnlyCollection<string> ids, CancellationToken cancellationToken);
}

public enum D1SearchSyncOperation
{
    Upsert,
    Delete
}

/// <summary>
/// One document that still failed after the last attempt. <paramref name="Id"/> is the search id (the playable id),
/// <paramref name="Attempts"/> is how many sends were made, and <paramref name="Error"/> is the last failure message.
/// The shape matches the failure record the write paths already return (failureIndexing): the id, the step and the
/// reason, timestamps in UTC.
/// </summary>
public sealed record D1SearchSyncFailure(
    string Id,
    D1SearchSyncOperation Operation,
    int Attempts,
    string Error,
    DateTime FailedAtUtc);

/// <param name="Upserted">Documents the Worker confirmed upserted.</param>
/// <param name="Deleted">Ids the Worker confirmed deleted.</param>
/// <param name="Failures">Documents that still failed after retry. Empty when everything succeeded or nothing was sent.</param>
public sealed record D1SearchSyncResult(
    int Upserted,
    int Deleted,
    IReadOnlyList<D1SearchSyncFailure> Failures)
{
    public bool Succeeded => Failures.Count == 0;

    public static D1SearchSyncResult Empty { get; } = new(0, 0, []);
}

public sealed class D1SearchSyncClient(
    ID1SearchIndexWriter writer,
    TimeProvider timeProvider,
    ILogger<D1SearchSyncClient> logger) : ID1SearchSyncClient
{
    /// <summary>Total sends per batch: the first attempt plus retries.</summary>
    public const int MaxAttempts = 3;

    /// <summary>Wait before the first retry; doubles before each later one.</summary>
    public static readonly TimeSpan BaseRetryDelay = TimeSpan.FromSeconds(2);

    public async Task<D1SearchSyncResult> UpsertDocuments(
        IReadOnlyCollection<D1SearchDocument> documents,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(documents);
        if (!writer.IsActive || documents.Count == 0)
        {
            return D1SearchSyncResult.Empty;
        }

        // The last copy of an id wins, as the writer's own normalisation does.
        var unique = documents
            .GroupBy(d => d.Id, StringComparer.Ordinal)
            .Select(g => g.Last())
            .ToArray();

        var upserted = 0;
        var failures = new List<D1SearchSyncFailure>();
        foreach (var batch in unique.Chunk(D1SearchIndexWriter.MaxUpsertsPerRequest))
        {
            var ids = batch.Select(d => d.Id).ToArray();
            var (ok, error, attempts) = await SendWithRetry(
                () => writer.Write(batch, [], cancellationToken),
                cancellationToken);
            if (ok)
            {
                upserted += batch.Length;
                continue;
            }

            failures.AddRange(RecordFailures(ids, D1SearchSyncOperation.Upsert, attempts, error));
        }

        return new D1SearchSyncResult(upserted, 0, failures);
    }

    public async Task<D1SearchSyncResult> DeleteDocuments(
        IReadOnlyCollection<string> ids,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (!writer.IsActive || ids.Count == 0)
        {
            return D1SearchSyncResult.Empty;
        }

        var unique = ids.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToArray();
        var deleted = 0;
        var failures = new List<D1SearchSyncFailure>();
        foreach (var batch in unique.Chunk(D1SearchIndexWriter.MaxDeletesPerRequest))
        {
            var (ok, error, attempts) = await SendWithRetry(
                () => writer.Write([], batch, cancellationToken),
                cancellationToken);
            if (ok)
            {
                deleted += batch.Length;
                continue;
            }

            failures.AddRange(RecordFailures(batch, D1SearchSyncOperation.Delete, attempts, error));
        }

        return new D1SearchSyncResult(0, deleted, failures);
    }

    /// <summary>
    /// Sends a batch until the writer reports success or <see cref="MaxAttempts"/> is reached, waiting
    /// <see cref="BaseRetryDelay"/> doubled before each retry. The writer resolves its own failures to a result, so
    /// only cancellation propagates.
    /// </summary>
    private async Task<(bool Ok, string Error, int Attempts)> SendWithRetry(
        Func<Task<D1SearchWriteResult>> send,
        CancellationToken cancellationToken)
    {
        string error = "unknown error";
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            try
            {
                var result = await send();
                if (result.Succeeded)
                {
                    return (true, string.Empty, attempt);
                }

                error = result.Error ?? error;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                error = ex.Message;
            }

            if (attempt < MaxAttempts)
            {
                var delay = TimeSpan.FromTicks(BaseRetryDelay.Ticks << (attempt - 1));
                logger.LogWarning(
                    "D1 search sync attempt {Attempt} of {MaxAttempts} failed; retrying in {DelaySeconds}s. {Error}",
                    attempt, MaxAttempts, delay.TotalSeconds, error);
                await Task.Delay(delay, timeProvider, cancellationToken);
            }
        }

        return (false, error, MaxAttempts);
    }

    private List<D1SearchSyncFailure> RecordFailures(
        IReadOnlyCollection<string> ids,
        D1SearchSyncOperation operation,
        int attempts,
        string error)
    {
        var failedAt = timeProvider.GetUtcNow().UtcDateTime;
        var records = ids
            .Select(id => new D1SearchSyncFailure(id, operation, attempts, error, failedAt))
            .ToList();
        foreach (var record in records)
        {
            logger.LogError(
                "D1 search sync {Operation} failed for '{Id}' after {Attempts} attempt(s); the document is out of step " +
                "until a later sync succeeds. {Error}",
                record.Operation, record.Id, record.Attempts, record.Error);
        }

        return records;
    }
}
