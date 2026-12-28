using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Persistence.Abstractions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace Api.Services.Podcasts;

/// <summary>A kind transfer of a podcast that is queued or running, so a second one is refused.</summary>
/// <param name="EnqueuedUtc">Set for a queued job; null when the worker holds the lock.</param>
public sealed record PodcastKindTransferInProgress(CatalogueParentKind TargetKind, DateTime? EnqueuedUtc)
{
    /// <summary>
    /// A fresh single-flight marker, or a fresh Queued job the worker has not picked up yet. Reads only; the enqueue
    /// and its preview both call this. A Queued job older than the lock window never reached the worker, so it does
    /// not count, and curators can enqueue again.
    /// </summary>
    public static async Task<PodcastKindTransferInProgress?> Find(
        IParentKindTransferLockStore lockStore,
        IParentKindTransferJobStore jobStore,
        Guid podcastId,
        DateTime now)
    {
        var marker = await lockStore.TryGet(podcastId);
        if (marker is not null && now - marker.LastAliveUtc < PodcastKindTransferService.LockStaleAfter)
        {
            return new PodcastKindTransferInProgress(marker.TargetKind, null);
        }

        var job = await jobStore.Get(podcastId);
        return job is { Phase: ParentKindTransferJobPhase.Queued } &&
               now - job.EnqueuedUtc < PodcastKindTransferService.LockStaleAfter
            ? new PodcastKindTransferInProgress(job.TargetKind, job.EnqueuedUtc)
            : null;
    }
}
