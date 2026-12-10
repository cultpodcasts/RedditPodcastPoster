using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Search;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.EntitySearchIndexer.D1Search;

/// <summary>What one retry run did, and the queue's state after it (#1709).</summary>
/// <param name="Ran">The writer is active and the queue was read.</param>
/// <param name="Due">Pending pushes whose next attempt time had passed, up to <see cref="D1SearchPushRetryPolicy.MaxRetriesPerRun"/>.</param>
/// <param name="Succeeded">Due pushes confirmed this run (their items were cleared).</param>
/// <param name="Failed">Due pushes not confirmed this run (their attempt counts were increased).</param>
/// <param name="Pending">Queued pushes still awaiting a retry, after the run.</param>
/// <param name="Abandoned">Queued pushes past the max attempts, after the run.</param>
public sealed record D1SearchPushRetryResult(
    bool Ran,
    int Due,
    int Succeeded,
    int Failed,
    int Pending,
    int Abandoned)
{
    public static D1SearchPushRetryResult Inactive { get; } = new(false, 0, 0, 0, 0, 0);
}

public interface ID1SearchPushRetryService
{
    /// <summary>
    /// Re-sends the queued pushes that are due, rebuilding each document from its current Cosmos state. A confirmed
    /// push clears its item; an unconfirmed one stays queued with its attempt count and next attempt time updated (or
    /// is abandoned at the max). Never throws for a D1 failure.
    /// </summary>
    Task<D1SearchPushRetryResult> RetryDue(CancellationToken cancellationToken);
}

/// <remarks>
/// The retry reuses the one sync client, so an unconfirmed retry is recorded by <see cref="ID1SearchPushFailureRecorder"/>
/// (the attempt count goes up there). A document that no longer exists or is no longer eligible is deleted from D1
/// instead, as the drip does. A document that cannot be built is recorded as a failed attempt.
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
    public async Task<D1SearchPushRetryResult> RetryDue(CancellationToken cancellationToken)
    {
        if (!writer.IsActive)
        {
            return D1SearchPushRetryResult.Inactive;
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var queued = await store.ListAsync(cancellationToken);
        var due = queued
            .Where(r => r.Status == D1SearchPushRetryStatus.Pending && r.NextAttemptUtc <= now)
            .OrderBy(r => r.NextAttemptUtc)
            .Take(D1SearchPushRetryPolicy.MaxRetriesPerRun)
            .ToList();

        var failedIds = new HashSet<string>(StringComparer.Ordinal);
        if (due.Count > 0)
        {
            await SendDue(due, failedIds, now, cancellationToken);
        }

        var succeeded = 0;
        foreach (var record in due)
        {
            if (failedIds.Contains(record.DocumentId))
            {
                continue;
            }

            await store.DeleteAsync(record.Operation, record.DocumentId, cancellationToken);
            succeeded++;
        }

        var after = due.Count == 0 ? queued : await store.ListAsync(cancellationToken);
        var pending = after.Count(r => r.Status == D1SearchPushRetryStatus.Pending);
        var abandoned = after.Count(r => r.Status == D1SearchPushRetryStatus.Abandoned);

        logger.LogInformation(
            "D1 search push retry: due {Due}, succeeded {Succeeded}, failed {Failed}; queued pending {Pending}, abandoned {Abandoned}.",
            due.Count, succeeded, due.Count - succeeded, pending, abandoned);

        return new D1SearchPushRetryResult(true, due.Count, succeeded, due.Count - succeeded, pending, abandoned);
    }

    /// <summary>Rebuilds the due documents and sends them. Fills <paramref name="failedIds"/> with the ids not confirmed.</summary>
    private async Task SendDue(
        IReadOnlyList<D1SearchPushRetry> due,
        HashSet<string> failedIds,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var upsertIds = due
            .Where(r => r.Operation == nameof(D1SearchSyncOperation.Upsert))
            .Select(r => r.DocumentId)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var candidates = new Dictionary<string, D1SearchCandidate>(StringComparer.Ordinal);
        if (upsertIds.Length > 0)
        {
            await foreach (var candidate in catalogue.ReadByIds(upsertIds, cancellationToken))
            {
                // The same id can come back twice when a playable changed kind; the one with a document wins.
                if (!candidates.TryGetValue(candidate.Id, out var prior) || prior.Document is null)
                {
                    candidates[candidate.Id] = candidate;
                }
            }
        }

        var documents = new List<D1SearchDocument>();
        var deleteIds = due
            .Where(r => r.Operation == nameof(D1SearchSyncOperation.Delete))
            .Select(r => r.DocumentId)
            .ToList();
        var buildFailures = new List<D1SearchSyncFailure>();

        foreach (var id in upsertIds)
        {
            if (!candidates.TryGetValue(id, out var candidate) || candidate.Excluded)
            {
                // Gone or no longer eligible: the D1 copy must go, as the drip would do.
                deleteIds.Add(id);
            }
            else if (candidate.BuildFailed || candidate.Document is null)
            {
                buildFailures.Add(new D1SearchSyncFailure(
                    id, D1SearchSyncOperation.Upsert, 1, "The document could not be built.", now, "BuildFailed"));
            }
            else
            {
                documents.Add(candidate.Document);
            }
        }

        if (buildFailures.Count > 0)
        {
            foreach (var failure in buildFailures)
            {
                failedIds.Add(failure.Id);
            }

            await failureRecorder.RecordAsync(buildFailures, cancellationToken);
        }

        if (documents.Count > 0)
        {
            var upserts = await syncClient.UpsertDocuments(documents, cancellationToken);
            foreach (var failure in upserts.Failures)
            {
                failedIds.Add(failure.Id);
            }
        }

        if (deleteIds.Count > 0)
        {
            var deletes = await syncClient.DeleteDocuments(deleteIds, cancellationToken);
            foreach (var failure in deletes.Failures)
            {
                failedIds.Add(failure.Id);
            }
        }
    }
}
