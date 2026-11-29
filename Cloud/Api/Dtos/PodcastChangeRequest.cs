using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Podcasts;

namespace Api.Dtos;

public class PodcastChangeRequest
{
    [JsonPropertyName("id")]
    public Guid? Id { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("lang")]
    public string? Language { get; set; }

    [JsonPropertyName("removed")]
    public bool? Removed { get; set; }

    [JsonPropertyName("indexAllEpisodes")]
    public bool? IndexAllEpisodes { get; set; }

    [JsonPropertyName("bypassShortEpisodeChecking")]
    public bool? BypassShortEpisodeChecking { get; set; }

    [JsonPropertyName("alwaysPromoteAsHero")]
    public bool? AlwaysPromoteAsHero { get; set; }

    /// <summary>
    /// When true with <c>removed</c>, hourly Index still includes this podcast (#1606). False clears to null.
    /// </summary>
    [JsonPropertyName("indexRemoved")]
    public bool? IndexRemoved { get; set; }

    [JsonPropertyName("releaseAuthority")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public Service? ReleaseAuthority { get; set; }

    [JsonPropertyName("unsetReleaseAuthority")]
    public bool? UnsetReleaseAuthority { get; set; }

    [JsonPropertyName("primaryPostService")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public Service? PrimaryPostService { get; set; }

    [JsonPropertyName("unsetPrimaryPostService")]
    public bool? UnsetPrimaryPostService { get; set; }

    [JsonPropertyName("spotifyId")]
    public string? SpotifyId { get; set; }

    [JsonPropertyName("appleId")]
    public long? AppleId { get; set; }

    [JsonPropertyName("nullAppleId")]
    public bool? NullAppleId { get; set; }

    /// <summary>
    /// BBC Sounds brand / programme PID. Empty string clears. Omitting leaves unchanged.
    /// </summary>
    [JsonPropertyName("bbcSoundsBrandPid")]
    public string? BbcSoundsBrandPid { get; set; }

    [JsonPropertyName("youTubePublicationDelay")]
    public string? YouTubePublishingDelayTimeSpan { get; set; }

    [JsonPropertyName("skipEnrichingFromYouTube")]
    public bool? SkipEnrichingFromYouTube { get; set; }

    [JsonPropertyName("twitterHandle")]
    public string? TwitterHandle { get; set; }

    [JsonPropertyName("blueskyHandle")]
    public string? BlueskyHandle { get; set; }

    [JsonPropertyName("enrichmentHashTags")]
    public string[]? EnrichmentHashTags { get; set; }

    [JsonPropertyName("hashTag")]
    public string? HashTag { get; set; }

    [JsonPropertyName("titleRegex")]
    public string? TitleRegex { get; set; }

    [JsonPropertyName("descriptionRegex")]
    public string? DescriptionRegex { get; set; }

    [JsonPropertyName("episodeMatchRegex")]
    public string? EpisodeMatchRegex { get; set; }

    [JsonPropertyName("episodeIncludeTitleRegex")]
    public string? EpisodeIncludeTitleRegex { get; set; }

    [JsonPropertyName("defaultSubject")]
    public string? DefaultSubject { get; set; }

    [JsonPropertyName("ignoreAllEpisodes")]
    public bool? IgnoreAllEpisodes { get; set; }

    [JsonPropertyName("youTubeChannelId")]
    public string? YouTubeChannelId { get; set; }

    [JsonPropertyName("youTubePlaylistId")]
    public string? YouTubePlaylistId { get; set; }

    /// <summary>
    /// When <c>true</c>, clears indexer-owned <c>youTubeIndexingHints</c> so the next indexing pass
    /// does a full playlist walk. Other fields are unchanged. Omitting or <c>false</c> leaves hints alone.
    /// </summary>
    [JsonPropertyName("clearYouTubeIndexingHints")]
    public bool? ClearYouTubeIndexingHints { get; set; }

    [JsonPropertyName("ignoredAssociatedSubjects")]
    public string[]? IgnoredAssociatedSubjects { get; set; }

    [JsonPropertyName("ignoredSubjects")]
    public string[]? IgnoredSubjects { get; set; }

    [JsonPropertyName("knownTerms")]
    public string[]? KnownTerms { get; set; }

    [JsonPropertyName("minimumDuration")]
    public string? MinimumDuration { get; set; }
}
