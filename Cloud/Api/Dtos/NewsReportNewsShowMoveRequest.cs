using System.Text.Json.Serialization;

namespace Api.Dtos;

/// <summary>Body of POST newsshow/{newsShowId}/reports/move (#1644).</summary>
public class NewsReportNewsShowMoveRequest
{
    /// <summary>Report ids to move (1-500). An empty array is a 400.</summary>
    [JsonPropertyName("reportIds")]
    public Guid[]? ReportIds { get; set; }
}
