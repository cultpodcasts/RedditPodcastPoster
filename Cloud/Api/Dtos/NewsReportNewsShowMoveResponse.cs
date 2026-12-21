using System.Text.Json.Serialization;
using Api.Contracts;

namespace Api.Dtos;

/// <summary>
/// Command outcome of POST newsshow/{newsShowId}/reports/move. The client GETs the news show for the read model.
/// </summary>
[ExportContract]
public sealed class NewsReportNewsShowMoveResponse
{
    [JsonPropertyName("targetNewsShowId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? TargetNewsShowId { get; init; }

    [JsonPropertyName("targetNewsShowName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetNewsShowName { get; init; }

    /// <summary>Report ids moved by this request (same ids, now under the show).</summary>
    [JsonPropertyName("movedReportIds")]
    public Guid[] MovedReportIds { get; init; } = [];

    /// <summary>Requested ids an earlier request already moved to the show (a re-send).</summary>
    [JsonPropertyName("alreadyMovedReportIds")]
    public Guid[] AlreadyMovedReportIds { get; init; } = [];

    /// <summary>Requested ids that are not news reports. Any of these refuses the whole request.</summary>
    [JsonPropertyName("notFoundReportIds")]
    public Guid[] NotFoundReportIds { get; init; } = [];

    /// <summary>Requested ids that are a TV episode, a film, or a YouTube video the target show already has as another report. Refuses the request.</summary>
    [JsonPropertyName("conflictReportIds")]
    public Guid[] ConflictReportIds { get; init; } = [];

    [JsonPropertyName("error")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Error { get; init; }

    /// <summary>
    /// True when the 409 is transient (an organisation or the show is being indexed; nothing written): re-send
    /// shortly. Omitted for id conflicts, which a re-send cannot fix.
    /// </summary>
    [JsonPropertyName("retryable")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Retryable { get; init; }
}
