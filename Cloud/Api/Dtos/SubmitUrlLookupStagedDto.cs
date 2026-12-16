using System.Text.Json.Serialization;

namespace Api.Dtos;

/// <summary>
/// The active staged item for a looked-up URL (#1813 PR B), shown only to its own submitter or a curator. Not
/// <c>[ExportContract]</c>, like the other submit lookup DTOs; the wire shape is documented in
/// <c>docs/staged-submissions.md</c>.
/// </summary>
public sealed class SubmitUrlLookupStagedDto
{
    [JsonPropertyName("id")]
    public required Guid Id { get; init; }

    /// <summary>The staged guess's content kind (<c>Guess.Kind</c>, e.g. <c>Episode</c>); omitted when the item has no guess.</summary>
    [JsonPropertyName("kind")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Kind { get; init; }
}

/// <summary>
/// The channel / show owner of an unknown podcast-platform link, derived server-side (never from the client), so the
/// website can offer to create the podcast or parent. Only ids and, for YouTube, the channel title.
/// </summary>
public sealed class SubmitUrlLookupOwnerDto
{
    /// <summary>The YouTube channel title; null for Spotify and Apple owners (Jon, 2026-12-16).</summary>
    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("ids")]
    public required SubmitUrlLookupOwnerIdsDto Ids { get; init; }
}

public sealed class SubmitUrlLookupOwnerIdsDto
{
    [JsonPropertyName("spotifyShowId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SpotifyShowId { get; init; }

    [JsonPropertyName("applePodcastId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? ApplePodcastId { get; init; }

    [JsonPropertyName("youTubeChannelId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? YouTubeChannelId { get; init; }
}
