using System.Text.Json.Serialization;
using Api.Contracts;

namespace Api.Dtos;

/// <summary>
/// Query read model of <c>POST episode/{podcastId}/{episodeId}/news/preview</c> (cultpodcasts/Api#501): what
/// <c>POST episode/{podcastId}/{episodeId}/news</c> would do with the same body. Nothing is changed.
/// </summary>
[ExportContract]
public class EpisodeNewsMovePreviewResponse
{
    /// <summary>False when the write would refuse the request; <see cref="Error"/> says why.</summary>
    [JsonPropertyName("wouldBeAccepted")]
    public bool WouldBeAccepted { get; set; }

    [JsonPropertyName("podcastId")]
    public Guid PodcastId { get; set; }

    [JsonPropertyName("episodeId")]
    public Guid EpisodeId { get; set; }

    /// <summary>The existing target organisation. Absent when it would be created.</summary>
    [JsonPropertyName("newsOrganisationId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? NewsOrganisationId { get; set; }

    [JsonPropertyName("newsOrganisationName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NewsOrganisationName { get; set; }

    [JsonPropertyName("wouldCreateOrganisation")]
    public bool WouldCreateOrganisation { get; set; }

    /// <summary>The episode row is already gone and its news report is in the organisation.</summary>
    [JsonPropertyName("alreadyMoved")]
    public bool AlreadyMoved { get; set; }

    /// <summary>The episode that would move, with the values it holds now.</summary>
    [JsonPropertyName("episode")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EpisodeNewsMovePreviewEpisode? Episode { get; set; }

    [JsonPropertyName("warnings")]
    public string[] Warnings { get; set; } = [];

    [JsonPropertyName("error")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Error { get; set; }

    /// <summary>True when the refusal is transient: ask again shortly.</summary>
    [JsonPropertyName("retryable")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Retryable { get; set; }

    [JsonPropertyName("redirectKey")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RedirectKey { get; set; }

    [JsonPropertyName("redirectTarget")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RedirectTarget { get; set; }
}

[ExportContract]
public class EpisodeNewsMovePreviewEpisode
{
    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("release")]
    public DateTime Release { get; set; }

    [JsonPropertyName("removed")]
    public bool Removed { get; set; }

    [JsonPropertyName("ignored")]
    public bool Ignored { get; set; }
}
