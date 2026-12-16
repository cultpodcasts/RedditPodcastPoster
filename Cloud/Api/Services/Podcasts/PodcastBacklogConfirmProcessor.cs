using Api.Models;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Indexing.Models;
using RedditPodcastPoster.Indexing.Services;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace Api.Services.Podcasts;

/// <summary>
/// Runs a backlog-confirm job (#1668) batch by batch. The preview's episodes are ordered deterministically (newest
/// first, then id); each batch is enriched and saved by one on-demand index run (<c>PreviewedEpisodes</c> = the
/// batch), and the offset is persisted after every batch. A batch cut by the on-demand budget is retried at half the
/// size. Everything is idempotent by episode id (the merge matches what is stored), so a crash, a redelivery or a
/// retry resumes at the persisted offset and never duplicates an episode or leaves a saved one unenriched.
/// </summary>
public class PodcastBacklogConfirmProcessor(
    IIndexer indexer,
    IBacklogConfirmJobStore jobStore,
    IIndexPreviewHandoffStore handoffStore,
    IEpisodeSearchIndexerService searchIndexerService,
    TimeProvider timeProvider,
    ILogger<PodcastBacklogConfirmProcessor> logger) : IPodcastBacklogConfirmProcessor
{
    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    public async Task ProcessAsync(PodcastBacklogConfirmQueueMessage message, CancellationToken cancellationToken)
    {
        var job = await jobStore.Get(message.PodcastId, cancellationToken);
        if (job is null || job.EnqueuedUtc != message.EnqueuedUtc)
        {
            logger.LogWarning(
                BacklogConfirmJobRules.JobSupersededMessagePrefix +
                " podcast-id='{PodcastId}'. The message's job was replaced or expired; nothing to do.",
                message.PodcastId);
            return;
        }

        if (job.Phase is BacklogConfirmJobPhase.Completed or BacklogConfirmJobPhase.Failed)
        {
            return;
        }

        if (job.Phase == BacklogConfirmJobPhase.Running && !BacklogConfirmJobRules.IsStale(job, Now))
        {
            logger.LogWarning(
                BacklogConfirmJobRules.JobSupersededMessagePrefix +
                " podcast-id='{PodcastId}'. Another worker is driving this job; nothing to do.",
                message.PodcastId);
            return;
        }

        var workerId = Guid.NewGuid();
        job.Phase = BacklogConfirmJobPhase.Running;
        job.WorkerId = workerId;
        job.StartedUtc ??= Now;
        job.LastProgressUtc = Now;
        job.FailureReason = null;
        job.CompletedUtc = null;
        job.ConsecutiveBatchFailures = 0;
        await jobStore.Save(job, cancellationToken);

        var podcastName = job.PodcastName ?? message.PodcastName ?? string.Empty;
        var snapshot = await handoffStore.TryGet(job.PodcastId, Now, cancellationToken);
        if (snapshot is null)
        {
            if (job.RequirePreview)
            {
                await Fail(job, BacklogConfirmJobRules.PreviewExpiredReason);
                return;
            }

            snapshot = await Discover(job, podcastName, cancellationToken);
            if (job.Phase == BacklogConfirmJobPhase.Failed)
            {
                return;
            }

            if (snapshot is null)
            {
                await RunEnrichOnly(job, cancellationToken);
                return;
            }
        }

        await handoffStore.Retain(
            job.PodcastId, snapshot.AttemptId, Now, BacklogConfirmJobRules.HandoffRetention, cancellationToken);

        var ordered = snapshot.Episodes
            .OrderByDescending(e => e.ReleaseUtc)
            .ThenBy(e => e.Id)
            .ToList();
        if (job.PreviewAttemptId != snapshot.AttemptId)
        {
            job.PreviewAttemptId = snapshot.AttemptId;
            job.ProcessedEpisodes = 0;
            job.SavedEpisodes = 0;
        }

        job.TotalEpisodes = ordered.Count;
        if (job.BatchSize <= 0)
        {
            job.BatchSize = BacklogConfirmJobRules.InitialBatchSize;
        }

        while (job.ProcessedEpisodes < job.TotalEpisodes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!await StillOwns(job, workerId, cancellationToken))
            {
                logger.LogWarning(
                    BacklogConfirmJobRules.JobSupersededMessagePrefix +
                    " podcast-id='{PodcastId}'. The job was taken over; stopping this worker.",
                    job.PodcastId);
                return;
            }

            var size = Math.Clamp(job.BatchSize, BacklogConfirmJobRules.MinimumBatchSize,
                BacklogConfirmJobRules.InitialBatchSize);
            var batch = ordered.Skip(job.ProcessedEpisodes).Take(size).ToList();
            job.LastProgressUtc = Now;
            await jobStore.Save(job, cancellationToken);

            IndexResponse response;
            try
            {
                response = await indexer.Index(job.PodcastId, BatchContext(batch));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogError(
                    ex,
                    BacklogConfirmJobRules.BatchFailedMessagePrefix +
                    " podcast-id='{PodcastId}' offset='{Offset}' batch-size='{BatchSize}'.",
                    job.PodcastId, job.ProcessedEpisodes, batch.Count);
                if (++job.ConsecutiveBatchFailures >= BacklogConfirmJobRules.MaxConsecutiveBatchFailures)
                {
                    await Fail(job,
                        $"Indexing a batch failed repeatedly ({ex.GetType().Name}). Progress is kept; confirm again to resume.");
                    return;
                }

                continue;
            }

            switch (response.IndexStatus)
            {
                case IndexStatus.Performed:
                    job.ProcessedEpisodes += batch.Count;
                    job.SavedEpisodes += response.UpdatedEpisodes?.Length ?? 0;
                    job.ConsecutiveBatchFailures = 0;
                    job.LastProgressUtc = Now;
                    await jobStore.Save(job, cancellationToken);
                    logger.LogInformation(
                        BacklogConfirmJobRules.BatchPersistedMessagePrefix +
                        " podcast-id='{PodcastId}' processed='{Processed}' total='{Total}' batch-size='{BatchSize}'.",
                        job.PodcastId, job.ProcessedEpisodes, job.TotalEpisodes, batch.Count);
                    await PushToSearch(job, response, cancellationToken);
                    break;
                case IndexStatus.TimedOut:
                    logger.LogWarning(
                        BacklogConfirmJobRules.BatchFailedMessagePrefix +
                        " podcast-id='{PodcastId}' offset='{Offset}' batch-size='{BatchSize}' timed-out='true'.",
                        job.PodcastId, job.ProcessedEpisodes, batch.Count);
                    job.BatchSize = Math.Max(BacklogConfirmJobRules.MinimumBatchSize, size / 2);
                    if (++job.ConsecutiveBatchFailures >= BacklogConfirmJobRules.MaxConsecutiveBatchFailures)
                    {
                        await Fail(job, BacklogConfirmJobRules.TimedOutReason);
                        return;
                    }

                    break;
                case IndexStatus.AlreadyRunning:
                    await Fail(job, BacklogConfirmJobRules.LeaseHeldReason);
                    return;
                default:
                    await Fail(job,
                        $"Indexing a batch answered {response.IndexStatus}. Progress is kept; confirm again to resume.");
                    return;
            }
        }

        await Complete(job);
        try
        {
            await handoffStore.Delete(job.PodcastId, snapshot.AttemptId, CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Failed to discard the preview hand-off of podcast '{PodcastId}'; it expires on its own.",
                job.PodcastId);
        }
    }

    private static RedditPodcastPoster.PodcastServices.Abstractions.Models.IndexingContext BatchContext(
        IReadOnlyList<Episode> batch) =>
        CuratorIndexingContext.CreateBacklog() with { UseBacklogPreviewHandoff = false, PreviewedEpisodes = batch };

    /// <summary>A direct confirm with no hand-off discovers here, inside the job, and keeps what it finds.</summary>
    private async Task<IndexPreviewHandoffSnapshot?> Discover(
        BacklogConfirmJob job,
        string podcastName,
        CancellationToken cancellationToken)
    {
        var preview = await indexer.Preview(podcastName, CuratorIndexingContext.CreateBacklog());
        switch (preview.IndexStatus)
        {
            case IndexStatus.Performed:
                var snapshot = await handoffStore.TryGet(job.PodcastId, Now, cancellationToken);
                if (snapshot is null)
                {
                    await Fail(job,
                        "The discovered episodes could not be kept for the import. Confirm again.");
                }

                return snapshot;
            case IndexStatus.NotPerformed:
                return null;
            case IndexStatus.TimedOut:
                await Fail(job, BacklogConfirmJobRules.TimedOutReason);
                return null;
            default:
                await Fail(job, $"Discovering the backlog answered {preview.IndexStatus}. Confirm again.");
                return null;
        }
    }

    /// <summary>A podcast that is not auto-indexed adds nothing: the backlog confirm only enriches what is stored, as before.</summary>
    private async Task RunEnrichOnly(BacklogConfirmJob job, CancellationToken cancellationToken)
    {
        var response = await indexer.Index(job.PodcastId, BatchContext([]));
        switch (response.IndexStatus)
        {
            case IndexStatus.Performed:
                job.SavedEpisodes += response.UpdatedEpisodes?.Length ?? 0;
                await Complete(job);
                await PushToSearch(job, response, cancellationToken);
                break;
            case IndexStatus.TimedOut:
                await Fail(job, BacklogConfirmJobRules.TimedOutReason);
                break;
            case IndexStatus.AlreadyRunning:
                await Fail(job, BacklogConfirmJobRules.LeaseHeldReason);
                break;
            default:
                await Fail(job, $"The backlog confirm answered {response.IndexStatus}.");
                break;
        }
    }

    private async Task<bool> StillOwns(BacklogConfirmJob job, Guid workerId, CancellationToken cancellationToken)
    {
        var stored = await jobStore.Get(job.PodcastId, cancellationToken);
        return stored is not null && stored.WorkerId == workerId && stored.EnqueuedUtc == job.EnqueuedUtc;
    }

    private async Task PushToSearch(
        BacklogConfirmJob job,
        IndexResponse response,
        CancellationToken cancellationToken)
    {
        var ids = response.UpdatedEpisodes?.Select(x => x.Episode.Id).Distinct().ToArray() ?? [];
        if (ids.Length == 0)
        {
            return;
        }

        try
        {
            await searchIndexerService.IndexEpisodes(ids, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Search is refreshed by the pull indexer too; a push failure must not roll back saved episodes.
            logger.LogWarning(
                ex,
                BacklogConfirmJobRules.SearchPushFailedMessagePrefix + " podcast-id='{PodcastId}' episodes='{Episodes}'.",
                job.PodcastId, ids.Length);
        }
    }

    private async Task Complete(BacklogConfirmJob job)
    {
        job.Phase = BacklogConfirmJobPhase.Completed;
        job.CompletedUtc = Now;
        job.LastProgressUtc = Now;
        await jobStore.Save(job, CancellationToken.None);
        logger.LogInformation(
            BacklogConfirmJobRules.JobCompletedMessagePrefix +
            " podcast-id='{PodcastId}' processed='{Processed}' saved='{Saved}'.",
            job.PodcastId, job.ProcessedEpisodes, job.SavedEpisodes);
    }

    private async Task Fail(BacklogConfirmJob job, string reason)
    {
        // A worker that no longer owns the job (another worker claimed it) must not overwrite the owner's state.
        if (job.WorkerId is { } workerId && !await StillOwns(job, workerId, CancellationToken.None))
        {
            logger.LogWarning(
                BacklogConfirmJobRules.JobSupersededMessagePrefix +
                " podcast-id='{PodcastId}'. Another worker owns the job; not recording failure '{Reason}'.",
                job.PodcastId, reason);
            return;
        }

        job.Phase = BacklogConfirmJobPhase.Failed;
        job.FailureReason = reason;
        job.CompletedUtc = Now;
        job.LastProgressUtc = Now;
        await jobStore.Save(job, CancellationToken.None);
        logger.LogError(
            BacklogConfirmJobRules.JobFailedMessagePrefix +
            " podcast-id='{PodcastId}' processed='{Processed}' total='{Total}' reason='{Reason}'.",
            job.PodcastId, job.ProcessedEpisodes, job.TotalEpisodes, reason);
    }
}
