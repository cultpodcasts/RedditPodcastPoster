using System.Text.Json.Serialization;
using Api.Contracts;

namespace Api.Dtos;

/// <summary>
/// What a proposal reads of an episode (cultpodcasts/Api#569): its ids, parent name, kind and the fields a proposal may
/// change, as stored. Nothing else.
/// </summary>
[ExportContract]
public class EpisodeEditFieldsDto
{
    [JsonPropertyName("id")]
    [JsonPropertyOrder(1)]
    public Guid Id { get; set; }

    [JsonPropertyName("podcastId")]
    [JsonPropertyOrder(2)]
    public Guid PodcastId { get; set; }

    [JsonPropertyName("podcastName")]
    [JsonPropertyOrder(3)]
    public string PodcastName { get; set; } = "";

    /// <summary><c>Episode</c>, <c>NewsReport</c>, <c>TvShowEpisode</c> or <c>Film</c>.</summary>
    [JsonPropertyName("contentKind")]
    [JsonPropertyOrder(4)]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ContentKindDto ContentKind { get; set; }

    /// <summary>The stored title, not the display form.</summary>
    [JsonPropertyName("title")]
    [JsonPropertyOrder(10)]
    public string Title { get; set; } = "";

    /// <summary>The stored description, not the display form.</summary>
    [JsonPropertyName("description")]
    [JsonPropertyOrder(20)]
    public string Description { get; set; } = "";

    [JsonPropertyName("subjects")] // pragma: allowlist secret
    [JsonPropertyOrder(70)]
    public List<string> Subjects { get; set; } = []; // pragma: allowlist secret

    [JsonPropertyName("searchTerms")]
    [JsonPropertyOrder(80)]
    public string? SearchTerms { get; set; }

    [JsonPropertyName("ignored")]
    [JsonPropertyOrder(90)]
    public bool Ignored { get; set; }

    [JsonPropertyName("removed")]
    [JsonPropertyOrder(91)]
    public bool Removed { get; set; }
}
