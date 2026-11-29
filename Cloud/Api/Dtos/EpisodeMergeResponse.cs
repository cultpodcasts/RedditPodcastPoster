using System.Text.Json.Serialization;
using Api.Contracts;

namespace Api.Dtos;

/// <summary>
/// Command outcome for POST episode/{podcastId}/{episodeId}/merge. The client GETs the target episode for its
/// read model (CQRS).
/// </summary>
[ExportContract]
public sealed class EpisodeMergeResponse
{
    [JsonPropertyName("targetEpisodeId")]
    public Guid? TargetEpisodeId { get; init; }

    /// <summary>Source episode ids retired by an Accepted merge. Omitted on failureIndexing 500s (sources kept).</summary>
    [JsonPropertyName("mergedSourceEpisodeIds")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid[]? MergedSourceEpisodeIds { get; init; }

    [JsonPropertyName("error")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Error { get; init; }

    [JsonPropertyName("failureIndexing")]
    public bool FailureIndexing { get; init; }
}
