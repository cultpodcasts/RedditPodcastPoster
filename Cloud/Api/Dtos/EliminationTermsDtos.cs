using System.Text.Json.Serialization;
using Api.Contracts;

namespace Api.Dtos;

/// <summary>
/// Query read model of <c>GET elimination-terms</c> (#1975): the terms the indexer drops episodes for, lower-cased,
/// de-duplicated and sorted. A term applies when items are indexed, to new
/// ones and to stored ones inside the indexing window; older stored items are removed only when the term was added
/// with <see cref="AddEliminationTermRequest.ApplyRetroactively"/>.
/// </summary>
[ExportContract]
public sealed class EliminationTermsResponse
{
    [JsonPropertyName("terms")]
    [JsonPropertyOrder(10)]
    public string[] Terms { get; init; } = [];
}

/// <summary>
/// Query read model of <c>GET elimination-terms/{term}/matches</c> (#2120): how many stored items adding the term with
/// <see cref="AddEliminationTermRequest.ApplyRetroactively"/> would mark removed.
/// </summary>
[ExportContract]
public sealed class EliminationTermMatchesResponse
{
    /// <summary>The term as it would be stored (trimmed, lower-cased).</summary>
    [JsonPropertyName("term")]
    [JsonPropertyOrder(10)]
    public required string Term { get; init; }

    [JsonPropertyName("episodes")]
    [JsonPropertyOrder(20)]
    public required int Episodes { get; init; }

    [JsonPropertyName("tvShowEpisodes")]
    [JsonPropertyOrder(30)]
    public required int TvShowEpisodes { get; init; }

    [JsonPropertyName("newsReports")]
    [JsonPropertyOrder(40)]
    public required int NewsReports { get; init; }
}

/// <summary>Command body of <c>POST elimination-terms</c>. The term is trimmed and stored lower-cased.</summary>
[ExportContract]
public sealed class AddEliminationTermRequest
{
    [JsonPropertyName("term")]
    [JsonPropertyOrder(10)]
    public required string Term { get; init; }

    /// <summary>
    /// When true, stored podcast episodes, TV episodes and news reports of any age that match the term are also marked
    /// removed, in the background (RPP #2072). When absent or false the term applies only within the index period.
    /// </summary>
    [JsonPropertyName("applyRetroactively")]
    [JsonPropertyOrder(20)]
    public bool? ApplyRetroactively { get; init; }
}
