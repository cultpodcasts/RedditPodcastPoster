using System.Text.Json.Serialization;
using Api.Contracts;

namespace Api.Dtos;

/// <summary>
/// Query read model of <c>GET podcast/index/{name}/backlog/status</c> (#1668): the backlog-confirm job of the podcast.
/// <see cref="Status"/> is <c>Idle</c> (no job), <c>Queued</c>, <c>Running</c>, <c>Completed</c> or <c>Failed</c>. A
/// <c>Failed</c> job keeps its progress; confirming again resumes it.
/// </summary>
[ExportContract]
public sealed class IndexPodcastBacklogJobStatusResponse
{
    [JsonPropertyName("status")]
    public string Status { get; init; } = "Idle";

    [JsonPropertyName("jobId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? JobId { get; init; }

    /// <summary>Episodes the job works through (the preview's set); 0 until the worker has taken it.</summary>
    [JsonPropertyName("totalEpisodes")]
    public int TotalEpisodes { get; init; }

    /// <summary>Leading episodes already enriched and saved (the resume point).</summary>
    [JsonPropertyName("processedEpisodes")]
    public int ProcessedEpisodes { get; init; }

    [JsonPropertyName("savedEpisodes")]
    public int SavedEpisodes { get; init; }

    [JsonPropertyName("batchSize")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int BatchSize { get; init; }

    [JsonPropertyName("failureReason")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FailureReason { get; init; }

    [JsonPropertyName("enqueuedUtc")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? EnqueuedUtc { get; init; }

    [JsonPropertyName("startedUtc")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? StartedUtc { get; init; }

    [JsonPropertyName("lastProgressUtc")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? LastProgressUtc { get; init; }

    [JsonPropertyName("completedUtc")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? CompletedUtc { get; init; }
}
