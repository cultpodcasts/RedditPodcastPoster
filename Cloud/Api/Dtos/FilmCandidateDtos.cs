using System.Text.Json.Serialization;
using Api.Contracts;

namespace Api.Dtos;

/// <summary>
/// Query read model of <c>GET episode/{podcastId}/{episodeId}/film-candidates</c> and
/// <c>GET DiscoveryCuration/{resultId}/film-candidates</c> (#2058): existing films ranked for one episode or discovery
/// result, best first.
/// </summary>
[ExportContract]
public sealed class FilmCandidatesResponse
{
    /// <summary>What was searched: the typed text, else the episode's title.</summary>
    [JsonPropertyName("query")]
    [JsonPropertyOrder(10)]
    public string Query { get; init; } = "";

    /// <summary>All matching films, of which <see cref="Films"/> holds the first <c>limit</c>.</summary>
    [JsonPropertyName("total")]
    [JsonPropertyOrder(20)]
    public int Total { get; init; }

    [JsonPropertyName("films")]
    [JsonPropertyOrder(30)]
    public FilmCandidateDto[] Films { get; init; } = [];

    /// <summary>
    /// Only for a discovery result: whether it belongs to a podcast that carries films, so the curator is asked.
    /// </summary>
    [JsonPropertyName("carriesFilms")]
    [JsonPropertyOrder(40)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? CarriesFilms { get; init; }

    /// <summary>
    /// Only for an episode: whether a curator already answered that it stays a podcast episode, so it is not asked
    /// again (#2195).
    /// </summary>
    [JsonPropertyName("keepAsPodcast")]
    [JsonPropertyOrder(50)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? KeepAsPodcast { get; init; }
}

[ExportContract]
public sealed class FilmCandidateDto
{
    [JsonPropertyName("id")]
    [JsonPropertyOrder(10)]
    public Guid Id { get; init; }

    [JsonPropertyName("name")]
    [JsonPropertyOrder(20)]
    public string Name { get; init; } = "";

    [JsonPropertyName("year")]
    [JsonPropertyOrder(30)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Year { get; init; }

    [JsonPropertyName("description")]
    [JsonPropertyOrder(40)]
    public string Description { get; init; } = "";

    [JsonPropertyName("subjects")]
    [JsonPropertyOrder(50)]
    public string[] Subjects { get; init; } = [];

    /// <summary>Omitted when the film's length is unknown.</summary>
    [JsonPropertyName("duration")]
    [JsonPropertyOrder(60)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Duration { get; init; }

    [JsonPropertyName("image")]
    [JsonPropertyOrder(70)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Uri? Image { get; init; }

    /// <summary><c>id</c> (the curator pasted its id), <c>strong</c> or <c>weak</c>.</summary>
    [JsonPropertyName("match")]
    [JsonPropertyOrder(80)]
    public string Match { get; init; } = "";
}
