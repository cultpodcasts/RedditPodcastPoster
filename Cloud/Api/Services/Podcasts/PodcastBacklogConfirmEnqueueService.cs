using Api.Models;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Indexing.Models;
using RedditPodcastPoster.Indexing.Services;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace Api.Services.Podcasts;

/// <summary>
/// Accepts a backlog confirm (#1668): resolves the podcast, refuses while a fresh job holds it, answers
/// <see cref="PodcastBacklogConfirmEnqueueStatus.PreviewExpired"/> when a confirm of a preview finds no live hand-off,
/// keeps that hand-off alive for the job, saves a Queued <see cref="BacklogConfirmJob"/> (resuming an earlier job of the
/// same preview) and enqueues the worker message. The HTTP request returns before any enrichment runs.
/// </summary>
public class PodcastBacklogConfirmEnqueueService(
    IIndexer indexer,
    IBacklogConfirmJobStore jobStore,
    IIndexPreviewHandoffStore handoffStore,
    IPodcastBacklogConfirmQueue queue,
    TimeProvider timeProvider,
    ILogger<PodcastBacklogConfirmEnqueueService> logger) : IPodcastBacklogConfirmEnqueueService
{
    public async Task<PodcastBacklogConfirmEnqueueResult> EnqueueAsync(
        PodcastBacklogIndexRequest request,
        CancellationToken cancellationToken)
    {
        var target = await indexer.ResolveTarget(request.PodcastName);
        if (target.PodcastId is not { } podcastId)
        {
            return new PodcastBacklogConfirmEnqueueResult(
                target.Failure == IndexStatus.NotFound
                    ? PodcastBacklogConfirmEnqueueStatus.NotFound
                    : PodcastBacklogConfirmEnqueueStatus.NotPerformed);
        }

        var jobId = BacklogConfirmJob.IdFor(podcastId);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var existing = await jobStore.Get(podcastId, cancellationToken);
        if (existing is { Phase: BacklogConfirmJobPhase.Queued or BacklogConfirmJobPhase.Running } &&
            !BacklogConfirmJobRules.IsStale(existing, now))
        {
            logger.LogWarning(
                "BacklogConfirmAlreadyRunning podcast-id='{PodcastId}' podcast-name='{PodcastName}' phase='{Phase}'.",
                podcastId, request.PodcastName, existing.Phase);
            return new PodcastBacklogConfirmEnqueueResult(
                PodcastBacklogConfirmEnqueueStatus.AlreadyRunning, jobId, podcastId, request.PodcastName,
                existing.EnqueuedUtc);
        }

        // One point read of the hand-off header decides the 409 previewExpired contract synchronously.
        var header = await handoffStore.Peek(podcastId, now, cancellationToken);
        if (header is not null &&
            await handoffStore.Retain(
                podcastId, header.AttemptId, now, BacklogConfirmJobRules.HandoffRetention, cancellationToken) is null)
        {
            header = null;
        }

        if (header is null && request.RequirePreview)
        {
            logger.LogWarning(
                Indexer.PreviewHandoffExpiredMessagePrefix +
                " podcast-id='{PodcastId}' podcast-name='{PodcastName}'. The preview hand-off expired or is missing; refusing the confirm so the curator can count again.",
                podcastId, request.PodcastName);
            return new PodcastBacklogConfirmEnqueueResult(
                PodcastBacklogConfirmEnqueueStatus.PreviewExpired, jobId, podcastId, request.PodcastName);
        }

        // Resume only the same preview's episode set: the persisted offset indexes into it and nothing else.
        var resumes = existing is not null && header is not null && existing.PreviewAttemptId == header.AttemptId;
        var job = new BacklogConfirmJob
        {
            PodcastId = podcastId,
            PodcastName = request.PodcastName,
            RequirePreview = request.RequirePreview,
            Phase = BacklogConfirmJobPhase.Queued,
            EnqueuedUtc = now,
            PreviewAttemptId = header?.AttemptId,
            TotalEpisodes = header?.EpisodeCount ?? 0,
            ProcessedEpisodes = resumes ? existing!.ProcessedEpisodes : 0,
            SavedEpisodes = resumes ? existing!.SavedEpisodes : 0,
            BatchSize = resumes && existing!.BatchSize > 0 ? existing.BatchSize : BacklogConfirmJobRules.InitialBatchSize
        };

        try
        {
            await jobStore.Save(job, cancellationToken);
            try
            {
                await queue.EnqueueAsync(
                    new PodcastBacklogConfirmQueueMessage
                    {
                        PodcastId = podcastId,
                        PodcastName = request.PodcastName,
                        RequirePreview = request.RequirePreview,
                        EnqueuedUtc = now
                    },
                    cancellationToken);
            }
            catch (Exception enqueueEx) when (enqueueEx is not OperationCanceledException)
            {
                logger.LogError(
                    enqueueEx,
                    "{method}: Queue send failed after saving the Queued backlog-confirm job for podcast '{podcastId}'; compensating to Failed.",
                    nameof(EnqueueAsync), podcastId);
                job.Phase = BacklogConfirmJobPhase.Failed;
                job.CompletedUtc = now;
                job.FailureReason = "Failed to enqueue the worker message.";
                await jobStore.Save(job, CancellationToken.None);
                return new PodcastBacklogConfirmEnqueueResult(
                    PodcastBacklogConfirmEnqueueStatus.Failed, jobId, podcastId, request.PodcastName);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(
                ex, "{method}: Failed to accept the backlog confirm for podcast '{podcastId}'.",
                nameof(EnqueueAsync), podcastId);
            return new PodcastBacklogConfirmEnqueueResult(
                PodcastBacklogConfirmEnqueueStatus.Failed, jobId, podcastId, request.PodcastName);
        }

        logger.LogInformation(
            BacklogConfirmJobRules.AcceptedMessagePrefix +
            " podcast-id='{PodcastId}' podcast-name='{PodcastName}' job-id='{JobId}' episodes='{Episodes}' resumed-from='{ResumedFrom}' require-preview='{RequirePreview}'.",
            podcastId, request.PodcastName, jobId, job.TotalEpisodes, job.ProcessedEpisodes, request.RequirePreview);
        return new PodcastBacklogConfirmEnqueueResult(
            PodcastBacklogConfirmEnqueueStatus.Queued, jobId, podcastId, request.PodcastName, now,
            job.ProcessedEpisodes);
    }
}
