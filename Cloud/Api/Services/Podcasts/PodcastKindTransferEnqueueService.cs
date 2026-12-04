using Microsoft.Extensions.Logging;
using Api.Models;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Persistence.Abstractions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace Api.Services.Podcasts;

/// <summary>
/// Accepts a kind-transfer command: validates the podcast and target, refuses when a fresh single-flight
/// marker is held or a Queued job already exists, writes a ParentKindTransferJobs job in
/// <see cref="ParentKindTransferJobPhase.Queued"/>, and enqueues work for the queue worker. The HTTP
/// request returns before the move runs.
/// </summary>
public class PodcastKindTransferEnqueueService(
    IPodcastRepository podcastRepository,
    IParentKindTransferLockStore lockStore,
    IParentKindTransferJobStore jobStore,
    IPodcastKindTransferQueue queue,
    TimeProvider timeProvider,
    ILogger<PodcastKindTransferEnqueueService> logger) : IPodcastKindTransferEnqueueService
{
    public async Task<PodcastKindTransferEnqueueResult> EnqueueAsync(
        Guid podcastId,
        PodcastKindTransferRequest request,
        CancellationToken cancellationToken)
    {
        if (request.TargetKind is not { } targetKind ||
            targetKind is not (CatalogueParentKind.TvShow or CatalogueParentKind.NewsOrganisation))
        {
            return new PodcastKindTransferEnqueueResult(PodcastKindTransferEnqueueStatus.InvalidTarget);
        }

        var podcast = await podcastRepository.GetPodcast(podcastId);
        if (podcast is null)
        {
            return new PodcastKindTransferEnqueueResult(
                PodcastKindTransferEnqueueStatus.NotFound, podcastId, targetKind);
        }

        cancellationToken.ThrowIfCancellationRequested();

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var marker = await lockStore.TryGet(podcastId);
        if (marker is not null && now - marker.LastAliveUtc < PodcastKindTransferService.LockStaleAfter)
        {
            return new PodcastKindTransferEnqueueResult(
                PodcastKindTransferEnqueueStatus.AlreadyRunning, podcastId, marker.TargetKind);
        }

        // Refuse a second POST while a fresh Queued job is waiting. A Queued job older than the
        // transfer lock window never reached the worker (the host poisoned the message). Stuck
        // Running with no fresh lock is the same recovery: curators can re-enqueue. An absent job (never written,
        // or expired by its Cosmos TTL) is no queued job, so the enqueue proceeds.
        var existingJob = await jobStore.Get(podcastId);
        if (existingJob is { Phase: ParentKindTransferJobPhase.Queued } &&
            now - existingJob.EnqueuedUtc < PodcastKindTransferService.LockStaleAfter)
        {
            return new PodcastKindTransferEnqueueResult(
                PodcastKindTransferEnqueueStatus.AlreadyRunning, podcastId, existingJob.TargetKind,
                existingJob.EnqueuedUtc);
        }

        var job = new ParentKindTransferJob
        {
            PodcastId = podcastId,
            TargetKind = targetKind,
            Phase = ParentKindTransferJobPhase.Queued,
            EnqueuedUtc = now
        };

        try
        {
            await jobStore.Save(job);
            try
            {
                await queue.EnqueueAsync(
                    new PodcastKindTransferQueueMessage
                    {
                        PodcastId = podcastId,
                        TargetKind = targetKind,
                        EnqueuedUtc = now
                    },
                    cancellationToken);
            }
            catch (Exception enqueueEx)
            {
                logger.LogError(
                    enqueueEx,
                    "{method}: Queue send failed after saving Queued job for podcast '{podcastId}'; compensating to Failed.",
                    nameof(EnqueueAsync),
                    podcastId);
                await jobStore.Save(new ParentKindTransferJob
                {
                    PodcastId = podcastId,
                    TargetKind = targetKind,
                    Phase = ParentKindTransferJobPhase.Failed,
                    EnqueuedUtc = now,
                    CompletedUtc = now,
                    FailureReason = "Failed to enqueue queue message."
                });
                return new PodcastKindTransferEnqueueResult(
                    PodcastKindTransferEnqueueStatus.Failed, podcastId, targetKind);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "{method}: Failed to enqueue kind transfer for podcast '{podcastId}' to {targetKind}.",
                nameof(EnqueueAsync),
                podcastId,
                targetKind);
            return new PodcastKindTransferEnqueueResult(
                PodcastKindTransferEnqueueStatus.Failed, podcastId, targetKind);
        }

        return new PodcastKindTransferEnqueueResult(
            PodcastKindTransferEnqueueStatus.Queued, podcastId, targetKind, now);
    }
}
