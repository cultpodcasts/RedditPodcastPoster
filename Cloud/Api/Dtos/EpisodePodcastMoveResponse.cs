using System.Text.Json.Serialization;
using Api.Contracts;

namespace Api.Dtos;

/// <summary>
/// Command outcome for POST episode/{podcastId}/{episodeId}/podcast. The client GETs the episode under the
/// target podcast for its read model.
/// </summary>
[ExportContract]
public sealed class EpisodePodcastMoveResponse
{
    [JsonPropertyName("targetPodcastId")]
    public Guid? TargetPodcastId { get; init; }

    [JsonPropertyName("targetPodcastName")]
    public string? TargetPodcastName { get; init; }

    [JsonPropertyName("episodeId")]
    public Guid? EpisodeId { get; init; }

    /// <summary>Canonical site path, e.g. <c>/podcast/New%20Name/{shortId}</c>.</summary>
    [JsonPropertyName("sitePath")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SitePath { get; init; }

    [JsonPropertyName("error")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Error { get; init; }

    [JsonPropertyName("failureIndexing")]
    public bool FailureIndexing { get; init; }
}
