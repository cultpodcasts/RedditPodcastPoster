using System.Text.Json.Serialization;
using Api.Contracts;

namespace Api.Dtos;

/// <summary>Body of <c>POST podcast/{targetId}/merge</c>.</summary>
[ExportContract]
public sealed class PodcastMergeRequest
{
    /// <summary>The podcast to merge into the target and then remove.</summary>
    [JsonPropertyName("sourceId")]
    public Guid SourceId { get; init; }
}

/// <summary>Where to read the state of a queued undo.</summary>
[ExportContract]
public sealed class PodcastMergeUndoAcceptedResponse
{
    [JsonPropertyName("statusPath")]
    [JsonPropertyOrder(10)]
    public required string StatusPath { get; init; }
}

/// <summary>Something an undo left as it was.</summary>
[ExportContract]
public sealed class PodcastMergeSkippedDto
{
    /// <summary>The source episode's id, or the source podcast's.</summary>
    [JsonPropertyName("id")]
    [JsonPropertyOrder(10)]
    public required Guid Id { get; init; }

    [JsonPropertyName("reason")]
    [JsonPropertyOrder(11)]
    public required string Reason { get; init; }
}

[ExportContract]
public sealed class PodcastMergeAcceptedResponse
{
    [JsonPropertyName("mergeId")]
    [JsonPropertyOrder(10)]
    public required Guid MergeId { get; init; }

    [JsonPropertyName("statusPath")]
    [JsonPropertyOrder(11)]
    public required string StatusPath { get; init; }
}

/// <summary>State and counts of one merge.</summary>
[ExportContract]
public sealed class PodcastMergeStatusResponse
{
    [JsonPropertyName("mergeId")]
    [JsonPropertyOrder(10)]
    public required Guid MergeId { get; init; }

    [JsonPropertyName("targetPodcastId")]
    [JsonPropertyOrder(11)]
    public required Guid TargetPodcastId { get; init; }

    [JsonPropertyName("sourcePodcastId")]
    [JsonPropertyOrder(12)]
    public required Guid SourcePodcastId { get; init; }

    /// <summary>Queued, Running, Completed, Failed, Incomplete, Undoing or Undone.</summary>
    [JsonPropertyName("state")]
    [JsonPropertyOrder(13)]
    public required string State { get; init; }

    [JsonPropertyName("moved")]
    [JsonPropertyOrder(14)]
    public required int Moved { get; init; }

    [JsonPropertyName("merged")]
    [JsonPropertyOrder(15)]
    public required int Merged { get; init; }

    [JsonPropertyName("leftBehind")]
    [JsonPropertyOrder(16)]
    public required int LeftBehind { get; init; }

    [JsonPropertyName("failureReason")]
    [JsonPropertyOrder(17)]
    public string? FailureReason { get; init; }

    [JsonPropertyName("enqueuedUtc")]
    [JsonPropertyOrder(18)]
    public required DateTimeOffset EnqueuedUtc { get; init; }

    [JsonPropertyName("startedUtc")]
    [JsonPropertyOrder(19)]
    public DateTimeOffset? StartedUtc { get; init; }

    [JsonPropertyName("completedUtc")]
    [JsonPropertyOrder(20)]
    public DateTimeOffset? CompletedUtc { get; init; }

    /// <summary>Episodes an undo put back.</summary>
    [JsonPropertyName("restored")]
    [JsonPropertyOrder(21)]
    public required int Restored { get; init; }

    /// <summary>What an undo left alone because it had changed since the merge.</summary>
    [JsonPropertyName("skipped")]
    [JsonPropertyOrder(22)]
    public required IReadOnlyList<PodcastMergeSkippedDto> Skipped { get; init; }
}
