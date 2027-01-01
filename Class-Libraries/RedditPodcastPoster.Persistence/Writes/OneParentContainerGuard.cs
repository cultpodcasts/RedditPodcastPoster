using Microsoft.Azure.Cosmos;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.Persistence.Writes;

/// <summary>
/// Keeps one id out of both the <c>Podcasts</c> and <c>NewsPodcasts</c> containers (ADR 0008), and decides who may
/// write past that rule: only a transfer holding its lock and running job.
/// </summary>
internal static class OneParentContainerGuard
{
    /// <summary>One point read of the other container (both are partitioned by <c>/id</c>).</summary>
    public static async Task EnsureAbsent(Container otherContainer, string otherContainerName, Guid id)
    {
        if (await StoredDocument.Read(otherContainer, id.ToString(), new PartitionKey(id.ToString())) != null)
        {
            throw new ParentInOtherContainerException(id, otherContainerName);
        }
    }

    public static async Task EnsureTransferHeld(
        IParentKindTransferLockStore locks,
        IParentKindTransferJobStore jobs,
        Guid id,
        ParentKindTransferLockHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.PodcastId != id || handle.TargetKind != CatalogueParentKind.NewsPodcast)
        {
            throw new ParentKindTransferNotHeldException(id, "the lock handle is not a NewsPodcast move of this id.");
        }

        var marker = await locks.TryGet(id);
        if (marker == null || marker.AttemptId != handle.AttemptId)
        {
            throw new ParentKindTransferNotHeldException(id, "the transfer lock is no longer held by this attempt.");
        }

        var job = await jobs.Get(id);
        if (job is not { TargetKind: CatalogueParentKind.NewsPodcast, Phase: ParentKindTransferJobPhase.Running })
        {
            throw new ParentKindTransferNotHeldException(id, "there is no running NewsPodcast transfer job.");
        }
    }
}
