using System.Text.Json.Serialization;
using Api.Contracts;

namespace Api.Dtos;

/// <summary>Query read model of <c>POST newsshow/{id}/reports/move/preview</c> (#2167). Nothing is changed. It takes no indexing lease, so it does not predict the write's transient "being indexed" refusal.</summary>
[ExportContract]
public sealed class NewsReportNewsShowMovePreviewResponse
{
    [JsonPropertyName("newsShowId")]
    public Guid NewsShowId { get; init; }

    [JsonPropertyName("newsShowName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NewsShowName { get; init; }

    [JsonPropertyName("wouldBeAccepted")]
    public bool WouldBeAccepted { get; init; }

    [JsonPropertyName("error")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Error { get; init; }

    [JsonPropertyName("reportIdsToMove")]
    public Guid[] ReportIdsToMove { get; init; } = [];

    [JsonPropertyName("reportIdsChangingOrganisation")]
    public Guid[] ReportIdsChangingOrganisation { get; init; } = [];

    [JsonPropertyName("alreadyMovedReportIds")]
    public Guid[] AlreadyMovedReportIds { get; init; } = [];

    [JsonPropertyName("notFoundReportIds")]
    public Guid[] NotFoundReportIds { get; init; } = [];

    [JsonPropertyName("conflictReportIds")]
    public Guid[] ConflictReportIds { get; init; } = [];
}
