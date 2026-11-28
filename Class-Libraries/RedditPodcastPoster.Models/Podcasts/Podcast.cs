using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Cosmos;

namespace RedditPodcastPoster.Models.Podcasts;

[CosmosSelector(ModelType.Podcast)]
public class Podcast : Publisher, IYouTubeIndexingSettings, IHasYouTubeIndexingSettings
{
    [JsonIgnore]
    public static readonly RegexOptions DescriptionFlags = RegexOptions.IgnoreCase | RegexOptions.Singleline;

    [JsonIgnore]
    public static readonly RegexOptions TitleFlags = RegexOptions.IgnoreCase;

    /// <summary>
    /// The one way to build a parent's display title regex: a podcast's <see cref="TitleRegex"/>, or a news
    /// organisation's or TV show's <c>indexing.titleRegex</c> carried on a post projection. Always uses
    /// <see cref="TitleFlags"/> (case-insensitive), so a pattern such as <c>\| 7NEWS</c> still matches a title the
    /// source or an earlier step cased as <c>| 7News</c> (#1378). Uses
    /// <see cref="DescriptionRegexTokens.MatchTimeout"/> so a pathological pattern cannot hang homepage publish or
    /// posting (#1383). Null when the pattern is null or blank.
    /// </summary>
    public static Regex? CreateTitleRegex(string? pattern) =>
        string.IsNullOrWhiteSpace(pattern)
            ? null
            : new Regex(pattern, TitleFlags, DescriptionRegexTokens.MatchTimeout);

    [JsonIgnore]
    public static readonly RegexOptions EpisodeMatchFlags = RegexOptions.Compiled;

    [JsonIgnore]
    public static readonly RegexOptions EpisodeIncludeTitleFlags = RegexOptions.Compiled | RegexOptions.IgnoreCase;

    public Podcast()
    {
        ModelType = ModelType.Podcast;
    }

    [JsonPropertyName("hasBundledEpisodes")]
    [JsonPropertyOrder(40)]
    public bool Bundles { get; set; }

    [JsonPropertyName("indexAllEpisodes")]
    [JsonPropertyOrder(50)]
    public bool IndexAllEpisodes { get; set; }

    [JsonPropertyName("ignoreAllEpisodes")]
    [JsonPropertyOrder(51)]
    public bool? IgnoreAllEpisodes { get; set; }

    [JsonPropertyName("bypassShortEpisodeChecking")]
    [JsonPropertyOrder(60)]
    public bool? BypassShortEpisodeChecking { get; set; }

    [JsonPropertyName("alwaysPromoteAsHero")]
    [JsonPropertyOrder(62)]
    public bool? AlwaysPromoteAsHero { get; set; }

    /// <summary>
    /// Indexed in Cosmos for curator/discovery, but never public search, homepage/hero/promotion, or social posting
    /// (#1606). Null/false means listed (omitted from Cosmos JSON). TV show / news organisation follow-up.
    /// </summary>
    [JsonPropertyName("unlisted")]
    [JsonPropertyOrder(63)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Unlisted { get; set; }

    [JsonPropertyName("minimumDuration")]
    [JsonPropertyOrder(61)]
    public TimeSpan? MinimumDuration { get; set; }

    [JsonPropertyName("releaseAuthority")]
    [JsonPropertyOrder(70)]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public Service? ReleaseAuthority { get; set; }

    [JsonPropertyName("primaryPostService")]
    [JsonPropertyOrder(80)]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public Service? PrimaryPostService { get; set; }

    [JsonPropertyName("spotifyId")]
    [JsonPropertyOrder(90)]
    public string SpotifyId { get; set; } = string.Empty;

    [JsonPropertyName("spotifyMarket")]
    [JsonPropertyOrder(100)]
    public string? SpotifyMarket { get; set; }

    [JsonPropertyName("spotifyEpisodesQueryIsExpensive")]
    [JsonPropertyOrder(110)]
    public bool? SpotifyEpisodesQueryIsExpensive { get; set; }

    /// <summary>
    /// Spotify show size (<c>total_episodes</c> / <c>Paging.Total</c>), refreshed free from pages already fetched.
    /// Null (all historic records) means unknown, treated as a large show. Never used for Apple.
    /// </summary>
    [JsonPropertyName("spotifyEpisodeCount")]
    [JsonPropertyOrder(111)]
    public int? SpotifyEpisodeCount { get; set; }

    [JsonPropertyName("appleId")]
    [JsonPropertyOrder(120)]
    public long? AppleId { get; set; }

    /// <summary>
    /// Apple show size, refreshed only from a completed full read or a quick catalogue lookup (iTunes trackCount).
    /// Null (all historic records) means unknown, treated as a large show. Never used for Spotify.
    /// </summary>
    [JsonPropertyName("appleEpisodeCount")]
    [JsonPropertyOrder(121)]
    public int? AppleEpisodeCount { get; set; }

    [JsonPropertyName("youTubeChannelId")]
    [JsonPropertyOrder(130)]
    public string YouTubeChannelId { get; set; } = string.Empty;

    [JsonPropertyName("youTubePlaylistId")]
    [JsonPropertyOrder(140)]
    public string YouTubePlaylistId { get; set; } = string.Empty;

    /// <summary>
    /// Channel that owns <see cref="YouTubePlaylistId"/> (playlists.list at playlist save). Used to skip the
    /// uploads-head hint when the parent channel does not own the playlist (#1183). Omitted when null/blank.
    /// </summary>
    [JsonPropertyName("youTubePlaylistOwnerChannelId")]
    [JsonPropertyOrder(142)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? YouTubePlaylistOwnerChannelId { get; set; }

    /// <summary>
    /// Former YouTube playlist ids (id + UTC replaced-at), newest last. Populated when
    /// <see cref="YouTubePlaylistId"/> changes through the playlist-id change helper.
    /// </summary>
    [JsonPropertyName("youTubePlaylistIdHistory")]
    [JsonPropertyOrder(141)]
    public List<YouTubePlaylistIdHistoryEntry>? YouTubePlaylistIdHistory { get; set; }

    /// <summary>
    /// Declared playlist ordering. Null: probe head order each pass (default). Arbitrary: manually
    /// curated playlist where position carries no date information — full walk + added-at filter.
    /// </summary>
    [JsonPropertyName("youTubePlaylistOrder")]
    [JsonPropertyOrder(150)]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public PlaylistOrder? YouTubePlaylistOrder { get; set; }

    [JsonPropertyName("youTubePublicationOffset")]
    [JsonPropertyOrder(151)]
    public long? YouTubePublicationOffset { get; set; }

    /// <summary>
    /// Set on unsaved podcasts from <c>CatalogueIndexingSource.ToTransientPodcast</c> (news / TV). When true with
    /// zero publishing delay, Spotify/Apple same-title matching uses a same-calendar-day window instead of the
    /// 14-day podcast threshold, because catalogue parents reuse short titles across days (#1161). Never persisted.
    /// </summary>
    [JsonIgnore]
    public bool CatalogueParentSameTitleMatching { get; set; }

    [JsonPropertyName("youTubePlaylistQueryIsExpensive")]
    [JsonPropertyOrder(160)]
    public bool? YouTubePlaylistQueryIsExpensive { get; set; }

    [JsonPropertyName("youTubeChannelSearchForbidden")]
    [JsonPropertyOrder(161)]
    public bool? YouTubeChannelSearchForbidden { get; set; }

    /// <summary>
    /// Indexer-owned hints for large YouTube playlists (see <see cref="Podcasts.YouTubeIndexingHints"/>). Omitted when null.
    /// </summary>
    [JsonPropertyName("youTubeIndexingHints")]
    [JsonPropertyOrder(165)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public YouTubeIndexingHints? YouTubeIndexingHints { get; set; }

    /// <summary>A podcast is its own YouTube indexing settings.</summary>
    [JsonIgnore]
    public IYouTubeIndexingSettings YouTubeIndexing => this;

    [JsonPropertyName("skipEnrichingFromYouTube")]
    [JsonPropertyOrder(170)]
    public bool? SkipEnrichingFromYouTube { get; set; }

    [JsonPropertyName("youTubeNotificationSubscriptionLeaseExpiry")]
    [JsonPropertyOrder(180)]
    public DateTime? YouTubeNotificationSubscriptionLeaseExpiry { get; set; }

    [JsonPropertyName("titleRegex")]
    [JsonPropertyOrder(200)]
    public string TitleRegex { get; set; } = string.Empty;

    [JsonPropertyName("descriptionRegex")]
    [JsonPropertyOrder(210)]
    public string DescriptionRegex { get; set; } = string.Empty;

    [JsonPropertyName("episodeMatchRegex")]
    [JsonPropertyOrder(220)]
    public string EpisodeMatchRegex { get; set; } = string.Empty;

    [JsonPropertyName("episodeIncludeTitleRegex")]
    [JsonPropertyOrder(230)]
    public string EpisodeIncludeTitleRegex { get; set; } = string.Empty;

    public bool HasExpensiveYouTubePlaylistQuery()
    {
        return YouTubePlaylistQueryIsExpensive.HasValue && YouTubePlaylistQueryIsExpensive.Value;
    }

    public bool HasArbitraryYouTubePlaylistOrder()
    {
        return YouTubePlaylistOrder == PlaylistOrder.Arbitrary;
    }

    public bool HasYouTubeChannelSearchForbidden()
    {
        return YouTubeChannelSearchForbidden.HasValue && YouTubeChannelSearchForbidden.Value;
    }

    public bool HasExpensiveSpotifyEpisodesQuery()
    {
        return SpotifyEpisodesQueryIsExpensive.HasValue && SpotifyEpisodesQueryIsExpensive.Value;
    }

    public TimeSpan YouTubePublishingDelay()
    {
        if (YouTubePublicationOffset == null)
        {
            return TimeSpan.Zero;
        }

        return TimeSpan.FromTicks(YouTubePublicationOffset.Value);
    }

    public bool HasIgnoreAllEpisodes()
    {
        return IgnoreAllEpisodes.HasValue && IgnoreAllEpisodes.Value;
    }

    /// <summary>True when the series is internal-only / unlisted (#1606).</summary>
    public bool IsUnlisted() => Unlisted == true;
}
