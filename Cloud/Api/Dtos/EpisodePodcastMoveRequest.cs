using System.Text.Json.Serialization;
using Api.Contracts;

namespace Api.Dtos;

[ExportContract]
public class EpisodePodcastMoveRequest
{
    [JsonPropertyName("targetPodcastId")]
    public Guid? TargetPodcastId { get; set; }

    [JsonPropertyName("targetPodcastName")]
    public string? TargetPodcastName { get; set; }
}
