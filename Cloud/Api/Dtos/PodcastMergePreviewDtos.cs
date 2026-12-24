using System.Text.Json.Serialization;
using Api.Contracts;

namespace Api.Dtos;

/// <summary>What a podcast merge would do with one episode of the source podcast.</summary>
[ExportContract]
public enum PodcastMergeActionDto
{
    Move,
    Merge,
    Conflict,
    LeftBehind
}

/// <summary>Why an episode is a conflict or is left behind.</summary>
[ExportContract]
public enum PodcastMergeReasonDto
{
    Removed,
    HeldForApproval,
    SeveralMatches,
    TargetRemoved,
    TargetHeldForApproval,
    DifferentSpotifyId,
    DifferentAppleId,
    DifferentYouTubeId,
    SameTargetAsAnother
}

[ExportContract]
public sealed class PodcastMergePreviewEpisodeDto
{
    [JsonPropertyName("episodeId")]
    [JsonPropertyOrder(10)]
    public required Guid EpisodeId { get; init; }

    [JsonPropertyName("title")]
    [JsonPropertyOrder(11)]
    public required string Title { get; init; }

    [JsonPropertyName("release")]
    [JsonPropertyOrder(12)]
    public required DateTimeOffset Release { get; init; }

    [JsonPropertyName("action")]
    [JsonPropertyOrder(13)]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public required PodcastMergeActionDto Action { get; init; }

    [JsonPropertyName("reason")]
    [JsonPropertyOrder(14)]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public PodcastMergeReasonDto? Reason { get; init; }

    /// <summary>The target podcast's matching episode, when there is exactly one.</summary>
    [JsonPropertyName("targetEpisodeId")]
    [JsonPropertyOrder(15)]
    public Guid? TargetEpisodeId { get; init; }

    [JsonPropertyName("targetTitle")]
    [JsonPropertyOrder(16)]
    public string? TargetTitle { get; init; }

    /// <summary>Posted, tweeted or posted to Bluesky: state a merge must carry.</summary>
    [JsonPropertyName("hasPostState")]
    [JsonPropertyOrder(17)]
    public required bool HasPostState { get; init; }
}

/// <summary>A podcast setting that differs between the two podcasts.</summary>
[ExportContract]
public sealed class PodcastMergeDifferenceDto
{
    [JsonPropertyName("field")]
    [JsonPropertyOrder(10)]
    public required string Field { get; init; }

    [JsonPropertyName("source")]
    [JsonPropertyOrder(11)]
    public string? Source { get; init; }

    [JsonPropertyName("target")]
    [JsonPropertyOrder(12)]
    public string? Target { get; init; }
}

/// <summary>Read model of <c>GET podcast/{targetId}/merge-preview?sourceId=</c> (#2036). Nothing is written.</summary>
[ExportContract]
public sealed class PodcastMergePreviewResponse
{
    [JsonPropertyName("targetPodcastId")]
    [JsonPropertyOrder(10)]
    public required Guid TargetPodcastId { get; init; }

    [JsonPropertyName("targetPodcastName")]
    [JsonPropertyOrder(11)]
    public required string TargetPodcastName { get; init; }

    [JsonPropertyName("sourcePodcastId")]
    [JsonPropertyOrder(12)]
    public required Guid SourcePodcastId { get; init; }

    [JsonPropertyName("sourcePodcastName")]
    [JsonPropertyOrder(13)]
    public required string SourcePodcastName { get; init; }

    [JsonPropertyName("episodes")]
    [JsonPropertyOrder(14)]
    public required IReadOnlyList<PodcastMergePreviewEpisodeDto> Episodes { get; init; }

    [JsonPropertyName("differences")]
    [JsonPropertyOrder(15)]
    public required IReadOnlyList<PodcastMergeDifferenceDto> Differences { get; init; }
}
