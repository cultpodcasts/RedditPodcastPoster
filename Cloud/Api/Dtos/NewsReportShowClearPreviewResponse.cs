using System.Text.Json.Serialization;
using Api.Contracts;

namespace Api.Dtos;

/// <summary>
/// Query read model of <c>POST newsshow/reports/clear/preview</c> (cultpodcasts/Api#412 D2): what
/// <c>POST newsshow/reports/clear</c> would do with the same body. Nothing is changed.
/// </summary>
[ExportContract]
public class NewsReportShowClearPreviewResponse
{
    /// <summary>False when the write would refuse the whole request; <see cref="Error"/> says why.</summary>
    [JsonPropertyName("wouldBeAccepted")]
    public bool WouldBeAccepted { get; set; }

    /// <summary>The reports that would be cleared, with the values they hold now (what an undo would restore).</summary>
    [JsonPropertyName("reports")]
    public NewsReportShowClearPreviewItem[] Reports { get; set; } = [];

    [JsonPropertyName("alreadyClearedReportIds")]
    public Guid[] AlreadyClearedReportIds { get; set; } = [];

    [JsonPropertyName("notFoundReportIds")]
    public Guid[] NotFoundReportIds { get; set; } = [];

    [JsonPropertyName("conflictReportIds")]
    public Guid[] ConflictReportIds { get; set; } = [];

    [JsonPropertyName("error")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Error { get; set; }
}

[ExportContract]
public class NewsReportShowClearPreviewItem
{
    [JsonPropertyName("reportId")]
    public Guid ReportId { get; set; }

    [JsonPropertyName("newsOrganisationId")]
    public Guid NewsOrganisationId { get; set; }

    [JsonPropertyName("newsShowId")]
    public Guid? NewsShowId { get; set; }

    [JsonPropertyName("newsShowName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NewsShowName { get; set; }
}
