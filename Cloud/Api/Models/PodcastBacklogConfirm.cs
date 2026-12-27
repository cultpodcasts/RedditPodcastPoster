using System.Text.Json.Serialization;

namespace Api.Models;

/// <summary>Outcome of accepting a backlog confirm (<c>POST podcast/index/{name}/backlog</c>, #1668).</summary>
public enum PodcastBacklogConfirmEnqueueStatus
{
    /// <summary>A job was saved Queued and its message sent (HTTP 202).</summary>
    Queued,
    NotFound,

    /// <summary>The name resolves to no podcast that can be indexed (HTTP 400).</summary>
    NotPerformed,

    /// <summary>A fresh job of this podcast is already Queued or Running (HTTP 409 indexingInProgress).</summary>
    AlreadyRunning,

    /// <summary>A confirm of a preview found no live preview hand-off (HTTP 409 previewExpired).</summary>
    PreviewExpired,

    Failed
}

/// <param name="JobId">The deterministic job id of the podcast (the <c>BacklogConfirmJobs</c> document id).</param>
/// <param name="ResumedFromEpisode">Episodes already saved by an earlier job of the same preview that this one skips.</param>
public sealed record PodcastBacklogConfirmEnqueueResult(
    PodcastBacklogConfirmEnqueueStatus Status,
    Guid? JobId = null,
    Guid? PodcastId = null,
    string? PodcastName = null,
    DateTime? EnqueuedUtc = null,
    int ResumedFromEpisode = 0);

/// <summary>Status of a podcast's backlog-confirm job, derived from the job document.</summary>
public enum PodcastBacklogConfirmJobQueryStatus
{
    /// <summary>No job (never run, or expired by its Cosmos ttl).</summary>
    Idle,
    Queued,
    Running,
    Completed,
    Failed,
    NotFound,

    /// <summary>The name matches no single podcast that can be backlog-indexed (HTTP 400).</summary>
    NotPerformed
}

public sealed record PodcastBacklogConfirmJobStatusResult(
    PodcastBacklogConfirmJobQueryStatus Status,
    Guid? JobId = null,
    Guid? PodcastId = null,
    string? PodcastName = null,
    int TotalEpisodes = 0,
    int ProcessedEpisodes = 0,
    int SavedEpisodes = 0,
    int BatchSize = 0,
    string? FailureReason = null,
    DateTime? EnqueuedUtc = null,
    DateTime? StartedUtc = null,
    DateTime? LastProgressUtc = null,
    DateTime? CompletedUtc = null);

/// <summary>Storage Queue message that starts (or resumes) a backlog-confirm job.</summary>
public sealed class PodcastBacklogConfirmQueueMessage
{
    public const string QueueName = "podcast-backlog-confirm";

    [JsonPropertyName("podcastId")]
    public Guid PodcastId { get; init; }

    [JsonPropertyName("podcastName")]
    public string? PodcastName { get; init; }

    [JsonPropertyName("requirePreview")]
    public bool RequirePreview { get; init; }

    /// <summary>Identifies the job this message belongs to: a message whose enqueue time no longer matches the stored job is superseded.</summary>
    [JsonPropertyName("enqueuedUtc")]
    public DateTime EnqueuedUtc { get; init; }
}
