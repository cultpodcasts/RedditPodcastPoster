using System.Text.Json.Serialization;

namespace Api.Dtos;

/// <summary>
/// Command outcome of POST tvshow/{tvShowId}/newsshow. The client GETs the news show for the read model.
/// </summary>
public sealed class TvShowNewsShowMoveResponse
{
    [JsonPropertyName("tvShowId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? TvShowId { get; init; }

    [JsonPropertyName("newsShowId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? NewsShowId { get; init; }

    [JsonPropertyName("newsShowName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NewsShowName { get; init; }

    /// <summary>Playable ids migrated from TV episodes to news reports (same ids).</summary>
    [JsonPropertyName("movedReportIds")]
    public Guid[] MovedReportIds { get; init; } = [];

    [JsonPropertyName("error")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Error { get; init; }

    [JsonPropertyName("retryable")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Retryable { get; init; }
}
