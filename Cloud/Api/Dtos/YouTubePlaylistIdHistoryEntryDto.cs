using System.Text.Json.Serialization;

namespace Api.Dtos;

/// <summary>
/// Boundary DTO for a former YouTube playlist id retained when the configured playlist was swapped (same wire shape as
/// the stored <c>YouTubePlaylistIdHistoryEntry</c>).
/// </summary>
public class YouTubePlaylistIdHistoryEntryDto
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    /// <summary>UTC instant when this id stopped being the active playlist id.</summary>
    [JsonPropertyName("replacedAt")]
    public DateTime ReplacedAt { get; set; }
}
