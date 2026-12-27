using System.Text.Json.Serialization;
using Api.Contracts;

namespace Api.Dtos;

/// <summary>Query read model of <c>POST podcast/{id}/kind/preview</c> (#2167). Nothing is changed.</summary>
[ExportContract]
public sealed class PodcastKindTransferPreviewResponse
{
    [JsonPropertyName("podcastId")]
    public Guid PodcastId { get; init; }

    [JsonPropertyName("podcastName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PodcastName { get; init; }

    [JsonPropertyName("targetKind")]
    public required string TargetKind { get; init; }

    [JsonPropertyName("wouldBeAccepted")]
    public bool WouldBeAccepted { get; init; }

    [JsonPropertyName("error")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Error { get; init; }

    [JsonPropertyName("code")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Code { get; init; }

    [JsonPropertyName("episodeCount")]
    public int EpisodeCount { get; init; }

    [JsonPropertyName("resumesEarlierTransfer")]
    public bool ResumesEarlierTransfer { get; init; }
}
