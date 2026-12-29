using Api.Dtos;
using Api.Models;
using RedditPodcastPoster.Models.Serialization;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace Api.Services.Podcasts;

public interface IPodcastMergeStatusService
{
    /// <returns>Null when this target has no such merge (never made, or expired).</returns>
    Task<PodcastMergeStatusResponse?> GetAsync(PodcastMergeStatusQuery query);
}

/// <summary>Query: reads the job document and changes nothing.</summary>
public class PodcastMergeStatusService(IParentMergeJobStore jobStore) : IPodcastMergeStatusService
{
    public async Task<PodcastMergeStatusResponse?> GetAsync(PodcastMergeStatusQuery query)
    {
        var job = await jobStore.Get(query.MergeId);
        if (job is null || job.TargetId != query.TargetId)
        {
            return null;
        }

        return new PodcastMergeStatusResponse
        {
            MergeId = job.Id,
            TargetPodcastId = job.TargetId,
            SourcePodcastId = job.SourceId,
            State = job.Phase.ToString(),
            Moved = job.Moved,
            Merged = job.Merged,
            LeftBehind = job.LeftBehind,
            FailureReason = job.FailureReason,
            Restored = job.Restored,
            Skipped = job.Skipped.Select(x => new PodcastMergeSkippedDto {Id = x.Id, Reason = x.Reason}).ToList(),
            EnqueuedUtc = UtcDateTimes.ToUtcOffset(job.EnqueuedUtc),
            StartedUtc = job.StartedUtc is { } started ? UtcDateTimes.ToUtcOffset(started) : null,
            CompletedUtc = job.CompletedUtc is { } completed ? UtcDateTimes.ToUtcOffset(completed) : null
        };
    }
}
