using Api.Dtos;
using Api.Models;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace Api.Services.Podcasts;

public interface IPodcastMergeEnqueueService
{
    Task<PodcastMergeEnqueueResult> EnqueueAsync(PodcastMergeCommand command, CancellationToken cancellationToken);
}

/// <summary>
/// Accepts a merge command (#1921): refuses what the preview refuses or calls a conflict, and a podcast that a merge or
/// kind transfer holds; then claims both podcasts, saves a Queued job and sends it to the worker.
/// </summary>
public class PodcastMergeEnqueueService(
    IPodcastMergePreviewService previewService,
    IParentMergeLockStore mergeLocks,
    IParentKindTransferLockStore kindLocks,
    IParentKindTransferJobStore kindJobs,
    IParentMergeJobStore jobStore,
    IPodcastMergeQueue queue,
    TimeProvider timeProvider,
    ILogger<PodcastMergeEnqueueService> logger) : IPodcastMergeEnqueueService
{
    public const string HeldByMergeError = "One of these podcasts is already being merged";
    public const string HeldByTransferError = "One of these podcasts is being moved to another kind";

    public async Task<PodcastMergeEnqueueResult> EnqueueAsync(
        PodcastMergeCommand command, CancellationToken cancellationToken)
    {
        var (targetId, sourceId) = command;
        var preview = await previewService.PreviewAsync(targetId, sourceId, cancellationToken);
        switch (preview.Status)
        {
            case PodcastMergePreviewStatus.BadRequest:
                return new PodcastMergeEnqueueResult(PodcastMergeEnqueueStatus.BadRequest, Error: preview.Error);
            case PodcastMergePreviewStatus.NotFound:
                return new PodcastMergeEnqueueResult(PodcastMergeEnqueueStatus.NotFound, Error: preview.Error);
            case PodcastMergePreviewStatus.Failed:
                return new PodcastMergeEnqueueResult(PodcastMergeEnqueueStatus.Failed);
        }

        var conflicts = preview.Preview!.Episodes.Count(x => x.Action == PodcastMergeActionDto.Conflict);
        if (conflicts > 0)
        {
            return new PodcastMergeEnqueueResult(
                PodcastMergeEnqueueStatus.Conflict,
                Error: $"{conflicts} episode(s) conflict. Resolve them first; the merge preview lists them");
        }

        var mergeId = Guid.NewGuid();
        var now = timeProvider.GetUtcNow().UtcDateTime;
        PodcastMergeClaim? claim = null;
        var queued = false;
        try
        {
            claim = await PodcastMergeClaim.TryTake(mergeLocks, targetId, sourceId, mergeId, now);
            if (claim is null)
            {
                return new PodcastMergeEnqueueResult(PodcastMergeEnqueueStatus.Conflict, Error: HeldByMergeError);
            }

            if (await PodcastKindTransferInProgress.Find(kindLocks, kindJobs, targetId, now) is not null ||
                await PodcastKindTransferInProgress.Find(kindLocks, kindJobs, sourceId, now) is not null)
            {
                return new PodcastMergeEnqueueResult(PodcastMergeEnqueueStatus.Conflict, Error: HeldByTransferError);
            }

            var job = new ParentMergeJob
            {
                Id = mergeId,
                TargetId = targetId,
                SourceId = sourceId,
                Phase = ParentMergeJobPhase.Queued,
                EnqueuedUtc = now
            };
            await jobStore.Save(job);
            try
            {
                await queue.EnqueueAsync(new PodcastMergeQueueMessage {MergeId = mergeId}, cancellationToken);
            }
            catch
            {
                job.Phase = ParentMergeJobPhase.Failed;
                job.CompletedUtc = now;
                job.FailureReason = "The merge could not be queued";
                await jobStore.Save(job);
                throw;
            }

            queued = true;
            return new PodcastMergeEnqueueResult(PodcastMergeEnqueueStatus.Queued, mergeId);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to queue the merge of podcast '{sourceId}' into '{targetId}'.", sourceId,
                targetId);
            return new PodcastMergeEnqueueResult(PodcastMergeEnqueueStatus.Failed);
        }
        finally
        {
            // A queued merge keeps both claims; the worker takes them over.
            if (!queued && claim is not null)
            {
                await claim.Release();
            }
        }
    }
}
