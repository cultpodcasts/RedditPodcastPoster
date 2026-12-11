using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Search;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.EntitySearchIndexer.D1Search;

/// <summary>The backoff and the max-attempts rule for queued D1 pushes (#1709).</summary>
public static class D1SearchPushRetryPolicy
{
    /// <summary>
    /// Total sends of one document before it is abandoned (the first send counts). With the 5-minute base and the 6-hour
    /// cap the waits are 5, 10, 20, 40, 80, 160, 320, 360, 360 minutes. Each is a minimum: retries run only in the hourly
    /// Publisher, so a wait is applied at the next hourly run. The waits sum to a minimum window of 22 h 35 min after the
    /// first failure (<see cref="RetryWindow"/>), long enough to ride out an overnight D1 outage.
    /// </summary>
    public const int MaxAttempts = 10;

    /// <summary>The delay after the first failed send. Each later failure doubles it.</summary>
    public static readonly TimeSpan BaseDelay = TimeSpan.FromMinutes(5);

    /// <summary>The longest delay between two sends.</summary>
    public static readonly TimeSpan MaxDelay = TimeSpan.FromHours(6);

    /// <summary>The most queued documents one retry run sends, oldest first. The rest wait for the next run.</summary>
    public const int MaxRetriesPerRun = 500;

    /// <summary>
    /// The sends per chunk in a retry run. After a chunk where more than half of its sends fail, the run stops sending
    /// (the writer is down) and the rest stay queued untouched, so a long outage does not add a Cosmos write per send
    /// (#1716).
    /// </summary>
    public const int SendChunkSize = 50;

    /// <summary>
    /// How long an abandoned push stays queued after its last failure (the one that abandoned it) before the retry job
    /// clears it (#1711). Seven days, the same retention as committed and discarded staged submissions.
    /// </summary>
    public static readonly TimeSpan AbandonedRetention = TimeSpan.FromDays(7);

    /// <summary>The most abandoned pushes one run clears, oldest first. The rest wait for the next hourly run.</summary>
    public const int MaxAbandonedClearedPerRun = 500;

    /// <summary>The minimum time from the first failure to the abandon: the sum of the waits after failures 1 to MaxAttempts - 1. Hourly runs can make it longer.</summary>
    public static TimeSpan RetryWindow =>
        TimeSpan.FromTicks(Enumerable.Range(1, MaxAttempts - 1).Sum(n => DelayAfter(n).Ticks));

    public static bool IsAbandoned(int attempts) => attempts >= MaxAttempts;

    /// <summary>The minimum wait after <paramref name="attempts"/> failed sends: 5, 10, 20 ... minutes, capped at <see cref="MaxDelay"/>. The actual send happens at the next hourly run.</summary>
    public static TimeSpan DelayAfter(int attempts)
    {
        var exponent = Math.Clamp(attempts - 1, 0, 20);
        var delay = TimeSpan.FromTicks(BaseDelay.Ticks * (1L << exponent));
        return delay > MaxDelay ? MaxDelay : delay;
    }

    /// <summary>The earliest UTC time the document may be sent again after a failure at <paramref name="failedAtUtc"/>.</summary>
    public static DateTime NextAttemptUtc(int attempts, DateTime failedAtUtc) =>
        DateTime.SpecifyKind(failedAtUtc, DateTimeKind.Utc) + DelayAfter(attempts);
}

/// <summary>
/// Persists each D1 push that was not confirmed, so it can be retried (#1709). The sync client calls it for every
/// failed document; a failed document that is already queued has its attempt count increased.
/// </summary>
public interface ID1SearchPushFailureRecorder
{
    /// <summary>
    /// Queues or updates each failure. Never throws for a store failure (logged at Error, the document is then not
    /// queued); only cancellation propagates.
    /// </summary>
    Task RecordAsync(IReadOnlyCollection<D1SearchSyncFailure> failures, CancellationToken cancellationToken);
}

public sealed class D1SearchPushFailureRecorder(
    ID1SearchPushRetryStore store,
    ILogger<D1SearchPushFailureRecorder> logger) : ID1SearchPushFailureRecorder
{
    /// <summary>
    /// Read-modify-write attempts for one queued item (#1715). Each attempt reads the item again, so a write that lost a
    /// race with another writer is applied to its current state. After this many conflicts the failure is logged at
    /// Warning and not recorded.
    /// </summary>
    public const int MaxWriteAttempts = 3;

    public async Task RecordAsync(IReadOnlyCollection<D1SearchSyncFailure> failures, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(failures);
        foreach (var failure in failures)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await RecordOne(failure, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                logger.LogError(ex,
                    "D1 search push retry: could not queue the failed {Operation} for document {DocumentId}. It is not " +
                    "retried by the retry job; the next drip or a later write may still send it.",
                    failure.Operation, failure.Id);
            }
        }
    }

    private async Task RecordOne(D1SearchSyncFailure failure, CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= MaxWriteAttempts; attempt++)
        {
            if (await TryRecordOnce(failure, cancellationToken))
            {
                return;
            }
        }

        logger.LogWarning(
            "D1 search push retry: the queued {Operation} for document {DocumentId} changed on each of {Attempts} " +
            "writes, so this failure's attempt was not recorded. The retry job still holds the earlier state.",
            failure.Operation, failure.Id, MaxWriteAttempts);
    }

    /// <returns>True when the item was written (or the failure was otherwise settled); false on an ETag conflict.</returns>
    private async Task<bool> TryRecordOnce(D1SearchSyncFailure failure, CancellationToken cancellationToken)
    {
        var operation = failure.Operation.ToString();
        var existing = await store.GetAsync(operation, failure.Id, cancellationToken);
        // Read before the record is changed: a store may hand back the same instance it was given.
        var wasAbandoned = existing?.Status == D1SearchPushRetryStatus.Abandoned;
        var attempts = (existing?.Attempts ?? 0) + failure.Attempts;
        var abandoned = D1SearchPushRetryPolicy.IsAbandoned(attempts);
        var failedAt = DateTime.SpecifyKind(failure.FailedAtUtc, DateTimeKind.Utc);

        var record = existing ?? new D1SearchPushRetry
        {
            Id = D1SearchPushRetry.CreateId(operation, failure.Id),
            DocumentId = failure.Id,
            Operation = operation,
            FirstFailedUtc = failedAt
        };
        record.ErrorClass = failure.ErrorClass;
        record.LastError = failure.Error;
        record.Attempts = attempts;
        record.LastFailedUtc = failedAt;
        record.NextAttemptUtc = abandoned
            ? failedAt
            : D1SearchPushRetryPolicy.NextAttemptUtc(attempts, failedAt);
        record.Status = abandoned ? D1SearchPushRetryStatus.Abandoned : D1SearchPushRetryStatus.Pending;

        if (!await store.SaveAsync(record, cancellationToken))
        {
            return false;
        }

        if (abandoned && !wasAbandoned)
        {
            logger.LogError(
                "D1 search push abandoned: {Operation} for document {DocumentId} failed {Attempts} times (max {MaxAttempts}); " +
                "it is not retried. Last error ({ErrorClass}): {Error}",
                operation, failure.Id, attempts, D1SearchPushRetryPolicy.MaxAttempts, failure.ErrorClass, failure.Error);
        }

        return true;
    }
}
