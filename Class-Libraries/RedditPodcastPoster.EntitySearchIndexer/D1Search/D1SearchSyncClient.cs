using Microsoft.Extensions.Logging;

namespace RedditPodcastPoster.EntitySearchIndexer.D1Search;

/// <summary>
/// The D1 search sync client for the write paths that push single-playable changes (#1707). It batches to the
/// Worker's request limits and sends each batch once through <see cref="ID1SearchIndexWriter"/>. The writer's own
/// single retry of a failed request is the only retry layer, so one batch costs at most two HTTP requests. Each batch
/// send is bounded by a timeout. A batch the writer does not confirm is returned as a <see cref="D1SearchSyncFailure"/>
/// for each of its documents, and each failure is queued for the retry job by <see cref="ID1SearchPushFailureRecorder"/>
/// (#1709). A D1, network, Auth0 or timeout failure is returned as a result, not thrown. Only cancellation of the
/// supplied token and a null argument propagate.
/// </summary>
public interface ID1SearchSyncClient
{
    /// <summary>
    /// Upserts the documents in batches of at most 100, each batch sent once. Wired: kind transfer, episode reparent and the TV show news-organisation facet re-push (#1414).
    /// Not wired: drip and reconcile, which keep their own path.
    /// </summary>
    Task<D1SearchSyncResult> UpsertDocuments(IReadOnlyCollection<D1SearchDocument> documents, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes the ids in batches of at most 1000, each batch sent once. Wired: kind transfer (removed episodes) only.
    /// </summary>
    Task<D1SearchSyncResult> DeleteDocuments(IReadOnlyCollection<string> ids, CancellationToken cancellationToken);
}

public enum D1SearchSyncOperation
{
    Upsert,
    Delete
}

/// <summary>
/// One document in a batch the writer did not confirm. <paramref name="Id"/> is the search id (the playable id),
/// <paramref name="Attempts"/> is how many times the client sent its batch (always
/// <see cref="D1SearchSyncClient.SendsPerBatch"/>; the writer's retry is inside that send), and
/// <paramref name="Error"/> is the failure message. <paramref name="FailedAtUtc"/> is in UTC.
/// <paramref name="ErrorClass"/> is the kind of failure: <c>Timeout</c>, <c>WriterFailed</c>, an exception type name,
/// or <c>BuildFailed</c>.
/// </summary>
public sealed record D1SearchSyncFailure(
    string Id,
    D1SearchSyncOperation Operation,
    int Attempts,
    string Error,
    DateTime FailedAtUtc,
    string ErrorClass = "Unclassified");

/// <param name="Upserted">Documents the writer confirmed upserted.</param>
/// <param name="Deleted">Ids the writer confirmed deleted.</param>
/// <param name="Failures">Documents whose batch was not confirmed. Empty when everything succeeded or nothing was sent.</param>
public sealed record D1SearchSyncResult(
    int Upserted,
    int Deleted,
    IReadOnlyList<D1SearchSyncFailure> Failures)
{
    public bool Succeeded => Failures.Count == 0;

    public static D1SearchSyncResult Empty { get; } = new(0, 0, []);
}

/// <param name="sendTimeout">The bound on one batch send. Defaults to <see cref="DefaultSendTimeout"/>.</param>
/// <param name="failureRecorder">Queues each failed document for the retry job (#1709). Null records nothing.</param>
public sealed class D1SearchSyncClient(
    ID1SearchIndexWriter writer,
    TimeProvider timeProvider,
    ILogger<D1SearchSyncClient> logger,
    TimeSpan? sendTimeout = null,
    ID1SearchPushFailureRecorder? failureRecorder = null) : ID1SearchSyncClient
{
    /// <summary>Sends per batch. The client calls the writer once; the writer's own single retry is inside that call.</summary>
    public const int SendsPerBatch = 1;

    /// <summary>
    /// The bound on one batch send. It is shorter than the writer's 30 s HTTP timeout, so a slow D1 cannot hold a
    /// request for long. A kind transfer runs one bounded send per batch.
    /// </summary>
    public static readonly TimeSpan DefaultSendTimeout = TimeSpan.FromSeconds(15);

    private readonly TimeSpan _sendTimeout = sendTimeout ?? DefaultSendTimeout;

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
            cancellationToken.ThrowIfCancellationRequested();
            var send = await SendBatch(batch, [], cancellationToken);
            if (send.Result.Succeeded)
            {
                upserted += send.Result.Upserted;
                continue;
            }

            var records = RecordFailures(batch.Select(d => d.Id).ToArray(), D1SearchSyncOperation.Upsert, send);
            await RecordQueued(records, cancellationToken);
            failures.AddRange(records);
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
            cancellationToken.ThrowIfCancellationRequested();
            var send = await SendBatch([], batch, cancellationToken);
            if (send.Result.Succeeded)
            {
                deleted += send.Result.Deleted;
                continue;
            }

            var records = RecordFailures(batch, D1SearchSyncOperation.Delete, send);
            await RecordQueued(records, cancellationToken);
            failures.AddRange(records);
        }

        return new D1SearchSyncResult(0, deleted, failures);
    }

    /// <summary>
    /// Sends one batch through the writer once, bounded by <see cref="_sendTimeout"/>. The writer resolves its own
    /// failures to a result. An exception (including the timeout) becomes a failed result; only cancellation of the
    /// caller's token propagates.
    /// </summary>
    private async Task<BatchSend> SendBatch(
        IReadOnlyCollection<D1SearchDocument> upserts,
        IReadOnlyCollection<string> deletes,
        CancellationToken cancellationToken)
    {
        using var sendCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        sendCts.CancelAfter(_sendTimeout);
        try
        {
            var result = await writer.Write(upserts, deletes, sendCts.Token);
            return new BatchSend(result, result.Succeeded ? null : "WriterFailed");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            var timedOut = sendCts.IsCancellationRequested;
            var error = timedOut
                ? $"D1 send did not finish within {_sendTimeout.TotalSeconds:0}s"
                : ex.Message;
            var result = new D1SearchWriteResult(true, false, 0, 0, 0, 0, error);
            return new BatchSend(result, timedOut ? "Timeout" : ex.GetType().Name);
        }
    }

    private List<D1SearchSyncFailure> RecordFailures(
        IReadOnlyList<string> ids,
        D1SearchSyncOperation operation,
        BatchSend send)
    {
        var failedAt = timeProvider.GetUtcNow().UtcDateTime;
        var reason = send.Result.Error ?? "unknown error";
        var errorClass = send.ErrorClass ?? "Unclassified";
        var records = ids
            .Select(id => new D1SearchSyncFailure(id, operation, SendsPerBatch, reason, failedAt, errorClass))
            .ToList();
        logger.LogError(
            "D1 search sync {Operation} failed for {Count} document(s) in one batch; they are queued for retry (#1709). " +
            "Sample ids: {SampleIds}. {Error}",
            operation, records.Count, string.Join(", ", ids.Take(3)), reason);
        return records;
    }

    private async Task RecordQueued(IReadOnlyCollection<D1SearchSyncFailure> records, CancellationToken cancellationToken)
    {
        if (failureRecorder is not null)
        {
            await failureRecorder.RecordAsync(records, cancellationToken);
        }
    }

    private sealed record BatchSend(D1SearchWriteResult Result, string? ErrorClass);
}
