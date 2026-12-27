using System.Text.Json.Serialization;
using RedditPodcastPoster.Indexing.Models;

namespace Api.Dtos;

public class IndexPodcastResponse
{
    [JsonPropertyName("indexedEpisodes")]
    public IndexedEpisode[]? IndexedEpisodes { get; set; }

    [JsonPropertyName("indexStatus")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public required IndexStatus IndexStatus { get; set; }

    [JsonPropertyName("searchIndexerState")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public SearchIndexerState SearchIndexerState { get; set; }

    /// <summary>
    /// True when a backlog index saved the episodes its preview found instead of walking the catalogue again
    /// (#1656). Omitted otherwise.
    /// </summary>
    [JsonPropertyName("usedPreview")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool UsedPreview { get; set; }

    /// <summary>With <see cref="UsedPreview"/>: what the run did and did not include. Omitted otherwise.</summary>
    [JsonPropertyName("message")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Message { get; set; }

    /// <summary>The <see cref="Message"/> of a run that indexed its preview's episodes.</summary>
    public const string UsedPreviewMessage =
        "Indexed the episodes found by the preview. Episodes published since the preview are not included; the next hourly index picks them up.";

    public class IndexedEpisode
    {
        [JsonPropertyName("podcastId")]
        public required Guid PodcastId { get; set; }

        [JsonPropertyName("episodeId")]
        public required Guid EpisodeId { get; set; }

        [JsonPropertyName("spotify")]
        public required bool Spotify { get; set; }

        [JsonPropertyName("apple")]
        public required bool Apple { get; set; }

        [JsonPropertyName("youtube")]
        public required bool YouTube { get; set; }

        [JsonPropertyName("subjects")]
        public required string[] Subjects { get; set; }
    }
}
