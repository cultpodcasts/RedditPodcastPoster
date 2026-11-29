using System.Text.Json.Serialization;
using Api.Contracts;

namespace Api.Dtos;

/// <summary>
/// Body of POST episode/{podcastId}/{episodeId}/merge: one or more <c>sourceEpisodeIds</c> in the same podcast
/// to merge into the path episode (the target).
/// </summary>
[ExportContract]
public class EpisodeMergeRequest
{
    [JsonPropertyName("sourceEpisodeIds")]
    public Guid[]? SourceEpisodeIds { get; set; }
}
