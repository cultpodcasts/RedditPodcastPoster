using System.Text.Json.Serialization;
using Api.Contracts;

namespace Api.Dtos;

/// <summary>
/// Query read model of the elimination-term previews (#2167): what adding or removing the term would do to the stored
/// list. Nothing is changed. Only the entries that would change are listed, never the whole list.
/// </summary>
[ExportContract]
public sealed class EliminationTermPreviewResponse
{
    /// <summary>The term as the write would treat it (trimmed, lower-cased).</summary>
    [JsonPropertyName("term")]
    public required string Term { get; init; }

    /// <summary>False when the write would refuse the request; <see cref="Error"/> says why.</summary>
    [JsonPropertyName("wouldBeAccepted")]
    public required bool WouldBeAccepted { get; init; }

    /// <summary>False when the write would store nothing new.</summary>
    [JsonPropertyName("wouldChange")]
    public required bool WouldChange { get; init; }

    /// <summary>Entries the stored list would gain, including re-normalised legacy entries.</summary>
    [JsonPropertyName("added")]
    public required string[] Added { get; init; }

    /// <summary>Entries the stored list would lose.</summary>
    [JsonPropertyName("removed")]
    public required string[] Removed { get; init; }

    [JsonPropertyName("countBefore")]
    public required int CountBefore { get; init; }

    [JsonPropertyName("countAfter")]
    public required int CountAfter { get; init; }

    [JsonPropertyName("error")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Error { get; init; }
}
