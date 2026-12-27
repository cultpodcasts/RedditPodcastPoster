using System.Text.Json.Serialization;
using Api.Contracts;

namespace Api.Dtos;

/// <summary>Query read model of <c>POST newsshow/{id}/preview</c> (#2167): what the PATCH would do. Nothing is changed.</summary>
[ExportContract]
public sealed class NewsShowChangePreviewResponse
{
    [JsonPropertyName("newsShowId")]
    public Guid NewsShowId { get; init; }

    [JsonPropertyName("wouldBeAccepted")]
    public bool WouldBeAccepted { get; init; }

    [JsonPropertyName("error")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Error { get; init; }

    [JsonPropertyName("code")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Code { get; init; }

    [JsonPropertyName("conflictingIds")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid[]? ConflictingIds { get; init; }

    [JsonPropertyName("changes")]
    public NewsShowFieldChange[] Changes { get; init; } = [];

    [JsonPropertyName("reportsToRefresh")]
    public int ReportsToRefresh { get; init; }
}

/// <summary>One stored field the PATCH would change; the values are JSON text.</summary>
[ExportContract]
public sealed class NewsShowFieldChange
{
    [JsonPropertyName("field")]
    public required string Field { get; init; }

    [JsonPropertyName("before")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Before { get; init; }

    [JsonPropertyName("after")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? After { get; init; }
}
