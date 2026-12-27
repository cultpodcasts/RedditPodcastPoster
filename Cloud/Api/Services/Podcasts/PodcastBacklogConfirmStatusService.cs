using Api.Models;
using RedditPodcastPoster.Indexing.Models;
using RedditPodcastPoster.Indexing.Services;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace Api.Services.Podcasts;

/// <summary>
/// Query-only status of a podcast's backlog-confirm job (#1668), read from the <c>BacklogConfirmJobs</c> document. A
/// Running job whose heartbeat is older than <see cref="BacklogConfirmJobRules.StaleAfter"/> is never authoritative
/// Running (its worker died): it reads as Failed, with its progress. A Queued job that stale never started. An absent
/// job (never run, or expired by its Cosmos ttl) is Idle, not an error.
/// </summary>
public class PodcastBacklogConfirmStatusService(
    IIndexer indexer,
    IBacklogConfirmJobStore jobStore,
    TimeProvider timeProvider) : IPodcastBacklogConfirmStatusService
{
    public async Task<PodcastBacklogConfirmJobStatusResult> GetAsync(
        string podcastName,
        CancellationToken cancellationToken)
    {
        var target = await indexer.ResolveTarget(podcastName);
        if (target.PodcastId is not { } podcastId)
        {
            return new PodcastBacklogConfirmJobStatusResult(
                target.Failure == IndexStatus.NotFound
                    ? PodcastBacklogConfirmJobQueryStatus.NotFound
                    : PodcastBacklogConfirmJobQueryStatus.NotPerformed,
                PodcastName: podcastName);
        }

        var job = await jobStore.Get(podcastId, cancellationToken);
        if (job is null)
        {
            return new PodcastBacklogConfirmJobStatusResult(
                PodcastBacklogConfirmJobQueryStatus.Idle, PodcastId: podcastId, PodcastName: podcastName);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var stale = BacklogConfirmJobRules.IsStale(job, now);
        var (status, reason) = job.Phase switch
        {
            BacklogConfirmJobPhase.Queued when stale =>
                (PodcastBacklogConfirmJobQueryStatus.Failed, BacklogConfirmJobRules.NeverStartedReason),
            BacklogConfirmJobPhase.Running when stale =>
                (PodcastBacklogConfirmJobQueryStatus.Failed, BacklogConfirmJobRules.WorkerStoppedReason),
            BacklogConfirmJobPhase.Queued => (PodcastBacklogConfirmJobQueryStatus.Queued, job.FailureReason),
            BacklogConfirmJobPhase.Running => (PodcastBacklogConfirmJobQueryStatus.Running, job.FailureReason),
            BacklogConfirmJobPhase.Completed => (PodcastBacklogConfirmJobQueryStatus.Completed, job.FailureReason),
            _ => (PodcastBacklogConfirmJobQueryStatus.Failed, job.FailureReason)
        };

        return new PodcastBacklogConfirmJobStatusResult(
            status,
            BacklogConfirmJob.IdFor(podcastId),
            podcastId,
            job.PodcastName ?? podcastName,
            job.TotalEpisodes,
            job.ProcessedEpisodes,
            job.SavedEpisodes,
            job.BatchSize,
            reason,
            job.EnqueuedUtc,
            job.StartedUtc,
            job.LastProgressUtc,
            job.CompletedUtc);
    }
}
