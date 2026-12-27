using System.Text.Json.Serialization;

namespace Api.Dtos;

/// <summary>
/// Boundary DTO for the indexer-owned YouTube playlist hints (same wire shape as the stored
/// <c>YouTubeIndexingHints</c>; read-only for curators). Every member is omitted when null.
/// </summary>
public class YouTubeIndexingHintsDto
{
    [JsonPropertyName("playlistId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PlaylistId { get; set; }

    [JsonPropertyName("lastFullWalk")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? LastFullWalk { get; set; }

    [JsonPropertyName("playlistItemCount")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? PlaylistItemCount { get; set; }

    [JsonPropertyName("uploadsCheckedThrough")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? UploadsCheckedThrough { get; set; }

    [JsonPropertyName("uploadsCheckedThroughVideoId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? UploadsCheckedThroughVideoId { get; set; }
}
