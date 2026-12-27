using Api.Models;

namespace Api.Dtos.Extensions;

public static class IndexPodcastBacklogJobResponseExtension
{
    /// <summary>Relative status route for <paramref name="podcastName"/>, as the client polls it.</summary>
    public static string BacklogStatusPath(string podcastName) =>
        $"podcast/index/{Uri.EscapeDataString(podcastName)}/backlog/status";

    public static IndexPodcastBacklogAcceptedResponse ToDto(this PodcastBacklogConfirmEnqueueResult result) =>
        new()
        {
            Status = result.Status.ToString(),
            JobId = result.JobId,
            EnqueuedUtc = result.EnqueuedUtc,
            ResumedFromEpisode = result.ResumedFromEpisode,
            StatusPath = result.PodcastName is { Length: > 0 } name ? BacklogStatusPath(name) : null
        };

    public static IndexPodcastBacklogJobStatusResponse ToDto(this PodcastBacklogConfirmJobStatusResult result) =>
        new()
        {
            Status = result.Status.ToString(),
            JobId = result.JobId,
            TotalEpisodes = result.TotalEpisodes,
            ProcessedEpisodes = result.ProcessedEpisodes,
            SavedEpisodes = result.SavedEpisodes,
            BatchSize = result.BatchSize,
            FailureReason = result.FailureReason,
            EnqueuedUtc = result.EnqueuedUtc,
            StartedUtc = result.StartedUtc,
            LastProgressUtc = result.LastProgressUtc,
            CompletedUtc = result.CompletedUtc
        };
}
