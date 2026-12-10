using Microsoft.Extensions.Logging;

namespace RedditPodcastPoster.EntitySearchIndexer.D1Search;

/// <summary>
/// The D1 search sync client for the write paths that push single-playable changes (#1707). It batches to the
/// Worker's request limits and sends each batch once through <see cref="ID1SearchIndexWriter"/>. The writer's own
/// single retry of a failed request is the only retry layer, so one batch costs at most two HTTP requests. Each batch
/// send is bounded by a timeout. A batch the writer does not confirm is returned as a <see cref="D1SearchSyncFailure"/>
/// for each of its documents. A D1, network, Auth0 or timeout failure is returned as a result, not thrown. Only
/// cancellation of the supplied token and a null argument propagate. Persisting and replaying the failures is #1709.
/// </summary>
public interface ID1SearchSyncClient
{
    /// <summary>
    /// Upserts the documents in batches of at most 100, each batch sent once. Wired: kind transfer and episode reparent.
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
/// </summary>
public sealed record D1SearchSyncFailure(
    string Id,
    D1SearchSyncOperation Operation,
    int Attempts,
    string Error,
    DateTime FailedAtUtc);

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
public sealed class D1SearchSyncClient(
    ID1SearchIndexWriter writer,
    TimeProvider timeProvider,
    ILogger<D1SearchSyncClient> logger,
    TimeSpan? sendTimeout = null) : ID1SearchSyncClient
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
            var result = await SendBatch(batch, [], cancellationToken);
            if (result.Succeeded)
            {
                upserted += result.Upserted;
                continue;
            }

            failures.AddRange(RecordFailures(batch.Select(d => d.Id).ToArray(), D1SearchSyncOperation.Upsert, result.Error));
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
            var result = await SendBatch([], batch, cancellationToken);
            if (result.Succeeded)
            {
                deleted += result.Deleted;
                continue;
            }

            failures.AddRange(RecordFailures(batch, D1SearchSyncOperation.Delete, result.Error));
        }

        return new D1SearchSyncResult(0, deleted, failures);
    }

    /// <summary>
    /// Sends one batch through the writer once, bounded by <see cref="_sendTimeout"/>. The writer resolves its own
    /// failures to a result. An exception (including the timeout) becomes a failed result; only cancellation of the
    /// caller's token propagates.
    /// </summary>
    private async Task<D1SearchWriteResult> SendBatch(
        IReadOnlyCollection<D1SearchDocument> upserts,
        IReadOnlyCollection<string> deletes,
        CancellationToken cancellationToken)
    {
        using var sendCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        sendCts.CancelAfter(_sendTimeout);
        try
        {
            return await writer.Write(upserts, deletes, sendCts.Token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            var error = sendCts.IsCancellationRequested
                ? $"D1 send did not finish within {_sendTimeout.TotalSeconds:0}s"
                : ex.Message;
            return new D1SearchWriteResult(true, false, 0, 0, 0, 0, error);
        }
    }

    private List<D1SearchSyncFailure> RecordFailures(
        IReadOnlyList<string> ids,
        D1SearchSyncOperation operation,
        string? error)
    {
        var failedAt = timeProvider.GetUtcNow().UtcDateTime;
        var reason = error ?? "unknown error";
        var records = ids
            .Select(id => new D1SearchSyncFailure(id, operation, SendsPerBatch, reason, failedAt))
            .ToList();
        logger.LogError(
            "D1 search sync {Operation} failed for {Count} document(s) in one batch; they are out of step until a later " +
            "sync succeeds. Sample ids: {SampleIds}. {Error}",
            operation, records.Count, string.Join(", ", ids.Take(3)), reason);
        return records;
    }
}
