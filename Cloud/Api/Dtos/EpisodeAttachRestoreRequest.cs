using System.Text.Json;
using System.Text.Json.Serialization;

namespace Api.Dtos;

/// <summary>
/// Body for <c>POST episode/{podcastId}/{episodeId}/undo-attach</c> (RPP #1876). <c>attachKind</c> is
/// <c>YouTubeAlternate</c>, <c>FilmTrailer</c> or <c>TvShowTrailer</c>; <c>targetKind</c> is <c>Episode</c>,
/// <c>TvShowEpisode</c>, <c>Film</c>, <c>NewsReport</c> or <c>TvShow</c> (TvShowTrailer only).
/// <c>episode</c> is the episode row exactly as in the downloader's dump (<c>episode/&lt;id&gt;.json</c>).
/// </summary>
public sealed class EpisodeAttachRestoreRequest
{
    [JsonPropertyName("attachKind")]
    public string? AttachKind { get; set; }

    [JsonPropertyName("targetKind")]
    public string? TargetKind { get; set; }

    [JsonPropertyName("targetId")]
    public Guid TargetId { get; set; }

    /// <summary>The raw dump row. Kept as JSON so the server reads it with the persistence serializer options.</summary>
    [JsonPropertyName("episode")]
    public JsonElement? Episode { get; set; }
}
