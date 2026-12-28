using Api.Models;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace Api.Services.Podcasts;

public interface IPodcastMergeUndoService
{
    Task<PodcastMergeEnqueueResult> EnqueueAsync(PodcastMergeUndoCommand command, CancellationToken cancellationToken);
}

/// <summary>
/// Accepts an undo (#2181): claims both podcasts, marks the merge Undoing and sends it to the merge worker. The job
/// document expires after a week and the backup after 90 days, so an expired job is rebuilt from its backup.
/// </summary>
public class PodcastMergeUndoService(
    IParentMergeJobStore jobStore,
    IParentMergeBackupStore backupStore,
    IParentMergeLockStore mergeLocks,
    IParentKindTransferLockStore kindLocks,
    IParentKindTransferJobStore kindJobs,
    IPodcastMergeQueue queue,
    TimeProvider timeProvider,
    ILogger<PodcastMergeUndoService> logger) : IPodcastMergeUndoService
{
    public const string AlreadyUndoneError = "This merge has already been undone";
    public const string StillRunningError = "This merge is still running";
    public const string NothingToUndoError = "This merge wrote nothing, so there is nothing to undo";

    public async Task<PodcastMergeEnqueueResult> EnqueueAsync(
        PodcastMergeUndoCommand command, CancellationToken cancellationToken)
    {
        var (targetId, mergeId) = command;
        var now = timeProvider.GetUtcNow().UtcDateTime;
        PodcastMergeClaim? claim = null;
        var queued = false;
        try
        {
            var job = await jobStore.Get(mergeId) ?? await Rebuild(mergeId, now, cancellationToken);
            if (job is null || job.TargetId != targetId)
            {
                return new PodcastMergeEnqueueResult(PodcastMergeEnqueueStatus.NotFound, Error: "Merge not found");
            }

            var refusal = job.Phase switch
            {
                ParentMergeJobPhase.Undone => AlreadyUndoneError,
                ParentMergeJobPhase.Queued or ParentMergeJobPhase.Running => StillRunningError,
                // An undo whose message was lost can be sent again once its claim has gone stale.
                ParentMergeJobPhase.Undoing when await PodcastMergeClaim.IsHeld(mergeLocks, targetId, now) =>
                    StillRunningError,
                _ when job.BackedUpRows is null => NothingToUndoError,
                _ => null
            };
            if (refusal is not null)
            {
                return Conflict(refusal);
            }

            claim = await PodcastMergeClaim.TryTake(mergeLocks, targetId, job.SourceId, mergeId, now);
            if (claim is null)
            {
                return Conflict(PodcastMergeEnqueueService.HeldByMergeError);
            }

            if (await PodcastKindTransferInProgress.Find(kindLocks, kindJobs, targetId, now) is not null ||
                await PodcastKindTransferInProgress.Find(kindLocks, kindJobs, job.SourceId, now) is not null)
            {
                return Conflict(PodcastMergeEnqueueService.HeldByTransferError);
            }

            var previous = job.Phase;
            job.Phase = ParentMergeJobPhase.Undoing;
            job.EnqueuedUtc = now;
            job.StartedUtc = null;
            job.CompletedUtc = null;
            job.FailureReason = null;
            job.Restored = 0;
            job.Skipped = [];
            await jobStore.Save(job);
            try
            {
                await queue.EnqueueAsync(new PodcastMergeQueueMessage {MergeId = mergeId}, cancellationToken);
            }
            catch
            {
                job.Phase = previous == ParentMergeJobPhase.Undoing ? ParentMergeJobPhase.Failed : previous;
                job.FailureReason = "The undo could not be queued";
                await jobStore.Save(job);
                throw;
            }

            queued = true;
            return new PodcastMergeEnqueueResult(PodcastMergeEnqueueStatus.Queued, mergeId);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to queue the undo of merge '{mergeId}'.", mergeId);
            return new PodcastMergeEnqueueResult(PodcastMergeEnqueueStatus.Failed);
        }
        finally
        {
            // A queued undo keeps both claims; the worker takes them over.
            if (!queued && claim is not null)
            {
                await claim.Release();
            }
        }
    }

    private static PodcastMergeEnqueueResult Conflict(string error) =>
        new(PodcastMergeEnqueueStatus.Conflict, Error: error);

    private async Task<ParentMergeJob?> Rebuild(Guid mergeId, DateTime now, CancellationToken cancellationToken)
    {
        var rows = await backupStore.GetByMerge(mergeId).ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            return null;
        }

        var removed = rows.Any(x => x.Outcome?.Action == ParentMergeAction.Removed);
        return new ParentMergeJob
        {
            Id = mergeId,
            TargetId = rows[0].TargetId,
            SourceId = rows[0].SourceId,
            Phase = removed ? ParentMergeJobPhase.Completed : ParentMergeJobPhase.Failed,
            EnqueuedUtc = now,
            BackedUpRows = rows.Count
        };
    }
}
