using System.Text.Json.Serialization;
using Api.Contracts;

namespace Api.Dtos;

/// <summary>
/// Podcast PATCH body. Null / omitted leaves a field unchanged; empty string clears string fields
/// (including <see cref="BbcSoundsBrandPid"/>).
/// </summary>
[ExportContract]
public class PodcastChangeRequest
{
    [JsonPropertyName("id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? Id { get; set; }

    [JsonPropertyName("name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; set; }

    [JsonPropertyName("lang")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Language { get; set; }

    [JsonPropertyName("removed")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Removed { get; set; }

    /// <summary>
    /// Publisher search terms. Empty string clears. Omitting leaves unchanged.
    /// Episodes denormalise these as <c>publisherSearchTerms</c> (#1621).
    /// </summary>
    [JsonPropertyName("searchTerms")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SearchTerms { get; set; }

    [JsonPropertyName("indexAllEpisodes")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? IndexAllEpisodes { get; set; }

    [JsonPropertyName("bypassShortEpisodeChecking")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? BypassShortEpisodeChecking { get; set; }

    [JsonPropertyName("alwaysPromoteAsHero")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? AlwaysPromoteAsHero { get; set; }

    /// <summary>Podcast carries films (#1872): true sets, false clears. Omit to leave unchanged.</summary>
    [JsonPropertyName("carriesFilms")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? CarriesFilms { get; set; }

    /// <summary>Films not offered to this podcast (#1938): replaces the list; empty clears it. Omit to leave unchanged.</summary>
    [JsonPropertyName("declinedFilmIds")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid[]? DeclinedFilmIds { get; set; }

    /// <summary>
    /// When true with <c>removed</c>, hourly Index still includes this podcast (#1606). False clears to null.
    /// </summary>
    [JsonPropertyName("indexRemoved")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? IndexRemoved { get; set; }

    [JsonPropertyName("releaseAuthority")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ServiceDto? ReleaseAuthority { get; set; }

    [JsonPropertyName("unsetReleaseAuthority")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? UnsetReleaseAuthority { get; set; }

    [JsonPropertyName("primaryPostService")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ServiceDto? PrimaryPostService { get; set; }

    [JsonPropertyName("unsetPrimaryPostService")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? UnsetPrimaryPostService { get; set; }

    [JsonPropertyName("spotifyId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SpotifyId { get; set; }

    [JsonPropertyName("appleId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? AppleId { get; set; }

    [JsonPropertyName("nullAppleId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? NullAppleId { get; set; }

    /// <summary>
    /// BBC Sounds brand / programme PID. Empty string clears. Omitting leaves unchanged.
    /// </summary>
    [JsonPropertyName("bbcSoundsBrandPid")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BbcSoundsBrandPid { get; set; }

    [JsonPropertyName("youTubePublicationDelay")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? YouTubePublishingDelayTimeSpan { get; set; }

    [JsonPropertyName("skipEnrichingFromYouTube")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? SkipEnrichingFromYouTube { get; set; }

    [JsonPropertyName("twitterHandle")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TwitterHandle { get; set; }

    [JsonPropertyName("blueskyHandle")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BlueskyHandle { get; set; }

    [JsonPropertyName("enrichmentHashTags")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? EnrichmentHashTags { get; set; }

    [JsonPropertyName("hashTag")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? HashTag { get; set; }

    [JsonPropertyName("titleRegex")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TitleRegex { get; set; }

    [JsonPropertyName("descriptionRegex")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DescriptionRegex { get; set; }

    [JsonPropertyName("episodeMatchRegex")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EpisodeMatchRegex { get; set; }

    [JsonPropertyName("episodeIncludeTitleRegex")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EpisodeIncludeTitleRegex { get; set; }

    [JsonPropertyName("defaultSubject")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DefaultSubject { get; set; }

    [JsonPropertyName("ignoreAllEpisodes")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? IgnoreAllEpisodes { get; set; }

    [JsonPropertyName("youTubeChannelId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? YouTubeChannelId { get; set; }

    [JsonPropertyName("youTubePlaylistId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? YouTubePlaylistId { get; set; }

    /// <summary>
    /// Further YouTube channels beside the main channel (#1615). Same shape as news organisations.
    /// Omitted leaves unchanged; <c>[]</c> clears.
    /// </summary>
    [JsonPropertyName("additionalYouTubeChannels")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AdditionalYouTubeChannelDto[]? AdditionalYouTubeChannels { get; set; }

    /// <summary>Older channel-id-only form of <see cref="AdditionalYouTubeChannels"/> (#1615).</summary>
    [JsonPropertyName("additionalYouTubeChannelIds")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? AdditionalYouTubeChannelIds { get; set; }

    /// <summary>
    /// When <c>true</c>, clears indexer-owned <c>youTubeIndexingHints</c> so the next indexing pass
    /// does a full playlist walk. Other fields are unchanged. Omitting or <c>false</c> leaves hints alone.
    /// </summary>
    [JsonPropertyName("clearYouTubeIndexingHints")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ClearYouTubeIndexingHints { get; set; }

    [JsonPropertyName("ignoredAssociatedSubjects")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? IgnoredAssociatedSubjects { get; set; }

    [JsonPropertyName("ignoredSubjects")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? IgnoredSubjects { get; set; }

    [JsonPropertyName("knownTerms")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? KnownTerms { get; set; }

    [JsonPropertyName("minimumDuration")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MinimumDuration { get; set; }
}
