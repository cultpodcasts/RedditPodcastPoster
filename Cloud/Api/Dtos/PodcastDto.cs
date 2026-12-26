using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Podcasts;

namespace Api.Dtos;

public class PodcastDto
{
    [JsonPropertyName("id")]
    public Guid? Id { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("lang")]
    public string? Language { get; set; }

    /// <summary>
    /// Publisher search terms denormalised onto episodes as <c>publisherSearchTerms</c> (#1621).
    /// Null when unset/cleared; same wire name as <see cref="PublisherFieldsDto.SearchTerms"/>.
    /// </summary>
    [JsonPropertyName("searchTerms")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SearchTerms { get; set; }

    [JsonPropertyName("removed")]
    public bool? Removed { get; set; }

    [JsonPropertyName("indexAllEpisodes")]
    public bool? IndexAllEpisodes { get; set; }

    [JsonPropertyName("bypassShortEpisodeChecking")]
    public bool? BypassShortEpisodeChecking { get; set; }

    [JsonPropertyName("alwaysPromoteAsHero")]
    public bool? AlwaysPromoteAsHero { get; set; }

    /// <summary>Podcast carries films (#1872). Omitted when off.</summary>
    [JsonPropertyName("carriesFilms")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? CarriesFilms { get; set; }

    [JsonPropertyName("declinedFilmIds")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid[]? DeclinedFilmIds { get; set; }

    /// <summary>
    /// When true with <c>removed</c>, hourly Index still includes this podcast (#1606).
    /// Omitted when null/false; GET may echo true.
    /// </summary>
    [JsonPropertyName("indexRemoved")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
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
    public long? AppleId { get; set; } = null;

    [JsonPropertyName("nullAppleId")]
    public bool? NullAppleId { get; set; }

    [JsonPropertyName("bbcSoundsBrandPid")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BbcSoundsBrandPid { get; set; }

    /// <summary>
    /// True when any episode under this podcast has a <c>services.bbcSounds</c> (or legacy
    /// <c>services.bbc</c>) URL. Curator UI uses this to gate BBC Sounds brand-PID URL lookup
    /// and the "are you sure this is a BBC podcast?" confirm (website #734).
    /// </summary>
    [JsonPropertyName("hasBbcSoundsEpisode")]
    public bool HasBbcSoundsEpisode { get; set; }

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

    /// <summary>Further YouTube channels beside the main channel (#1615). Empty when none.</summary>
    [JsonPropertyName("additionalYouTubeChannels")]
    public AdditionalYouTubeChannelDto[] AdditionalYouTubeChannels { get; set; } = [];

    /// <summary>Channel ids of <see cref="AdditionalYouTubeChannels"/>, in order (older clients).</summary>
    [JsonPropertyName("additionalYouTubeChannelIds")]
    public string[] AdditionalYouTubeChannelIds { get; set; } = [];

    /// <summary>Former YouTube playlist ids (id + replaced-at UTC), newest last. Read-only for operators.</summary>
    [JsonPropertyName("youTubePlaylistIdHistory")]
    public YouTubePlaylistIdHistoryEntry[]? YouTubePlaylistIdHistory { get; set; }

    /// <summary>
    /// Indexer-owned YouTube playlist walk hints (read-only). Null when none, or when the stored
    /// <c>playlistId</c> does not match the current YouTube playlist (next pass does a full walk).
    /// Clear via PATCH <c>clearYouTubeIndexingHints: true</c>.
    /// </summary>
    [JsonPropertyName("youTubeIndexingHints")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public YouTubeIndexingHints? YouTubeIndexingHints { get; set; }

    [JsonPropertyName("ignoredAssociatedSubjects")]
    public string[]? IgnoredAssociatedSubjects { get; set; }

    [JsonPropertyName("ignoredSubjects")]
    public string[]? IgnoredSubjects { get; set; }

    [JsonPropertyName("knownTerms")]
    public string[]? KnownTerms { get; set; }

    [JsonPropertyName("minimumDuration")]
    public string? MinimumDuration { get; set; }
}