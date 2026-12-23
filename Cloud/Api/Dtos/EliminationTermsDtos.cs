using System.Text.Json.Serialization;
using Api.Contracts;

namespace Api.Dtos;

/// <summary>
/// Query read model of <c>GET elimination-terms</c> (#1975): the terms the indexer drops episodes for, lower-cased,
/// de-duplicated and sorted. A term only affects episodes at index time; it never removes already-indexed episodes.
/// </summary>
[ExportContract]
public sealed class EliminationTermsResponse
{
    [JsonPropertyName("terms")]
    [JsonPropertyOrder(10)]
    public string[] Terms { get; init; } = [];
}

/// <summary>Command body of <c>POST elimination-terms</c>. The term is trimmed and stored lower-cased.</summary>
[ExportContract]
public sealed class AddEliminationTermRequest
{
    [JsonPropertyName("term")]
    [JsonPropertyOrder(10)]
    public required string Term { get; init; }
}
