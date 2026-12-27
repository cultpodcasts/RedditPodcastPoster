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
    IParentMergeLockStore mergeLocks,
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
        // Refuse a second POST while one is queued or running. A stuck job older than the lock window, or an absent one
        // (never written, or expired by its Cosmos TTL), lets the enqueue proceed.
        if (await PodcastKindTransferInProgress.Find(lockStore, jobStore, podcastId, now) is { } running)
        {
            return new PodcastKindTransferEnqueueResult(
                PodcastKindTransferEnqueueStatus.AlreadyRunning, podcastId, running.TargetKind, running.EnqueuedUtc);
        }

        if (await PodcastMergeClaim.IsHeld(mergeLocks, podcastId, now))
        {
            return new PodcastKindTransferEnqueueResult(
                PodcastKindTransferEnqueueStatus.AlreadyRunning, podcastId, targetKind);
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
