using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using RedditPodcastPoster.Models.Cosmos;

namespace RedditPodcastPoster.Models.Podcasts;

[CosmosSelector(ModelType.Podcast)]
public class Podcast : PodcastBase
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

    /// <summary>
    /// Transient podcast the indexer runs for one of <see cref="AdditionalYouTubeChannels"/> (#1615): same discovery /
    /// filter / duration rules as this podcast, with <paramref name="channelId"/> as its only YouTube source (whole
    /// channel or that entry's optional playlist). That channel's expensive-query and search-forbidden flags are
    /// carried. The main channel's playlist, history, order and hints, its flags, and Spotify / Apple ids are not
    /// carried, so the pass is YouTube-only and the main channel's indexer state is never moved by it. A channel that
    /// is not one of <see cref="AdditionalYouTubeChannels"/> is read as a whole channel with no flags.
    /// </summary>
    public Podcast ToTransientPodcastForAdditionalYouTubeChannel(string channelId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channelId);
        var channel = AdditionalYouTubeChannelFor(channelId);
        return new Podcast
        {
            Id = Id,
            Name = Name,
            Description = Description,
            LatestReleased = LatestReleased,
            Language = Language,
            LastIndexed = LastIndexed,
            Removed = Removed,
            IndexRemoved = IndexRemoved,
            PublisherName = PublisherName,
            TwitterHandle = TwitterHandle,
            BlueskyHandle = BlueskyHandle,
            HashTag = HashTag,
            EnrichmentHashTags = EnrichmentHashTags is null ? null : [.. EnrichmentHashTags],
            IgnoredAssociatedSubjects = IgnoredAssociatedSubjects is null ? null : [.. IgnoredAssociatedSubjects],
            IgnoredSubjects = IgnoredSubjects is null ? null : [.. IgnoredSubjects],
            DefaultSubject = DefaultSubject,
            SearchTerms = SearchTerms,
            KnownTerms = KnownTerms is null ? null : [.. KnownTerms],
            Bundles = Bundles,
            IndexAllEpisodes = IndexAllEpisodes,
            IgnoreAllEpisodes = IgnoreAllEpisodes,
            BypassShortEpisodeChecking = BypassShortEpisodeChecking,
            MinimumDuration = MinimumDuration,
            AlwaysPromoteAsHero = AlwaysPromoteAsHero,
            CarriesFilms = CarriesFilms,
            DeclinedFilmIds = DeclinedFilmIds is null ? null : [.. DeclinedFilmIds],
            ReleaseAuthority = ReleaseAuthority,
            PrimaryPostService = PrimaryPostService,
            YouTubePublicationOffset = YouTubePublicationOffset,
            TitleRegex = TitleRegex,
            DescriptionRegex = DescriptionRegex,
            EpisodeMatchRegex = EpisodeMatchRegex,
            EpisodeIncludeTitleRegex = EpisodeIncludeTitleRegex,
            YouTubeChannelId = channelId.Trim(),
            YouTubePlaylistId = channel?.YouTubePlaylistId ?? string.Empty,
            YouTubePlaylistOwnerChannelId = channel?.YouTubePlaylistId is null ? null : channelId.Trim(),
            YouTubePlaylistIdHistory = null,
            YouTubePlaylistOrder = null,
            YouTubePlaylistQueryIsExpensive = channel?.YouTubePlaylistQueryIsExpensive,
            YouTubeIndexingHints = null,
            YouTubeChannelSearchForbidden = channel?.YouTubeChannelSearchForbidden,
            SkipEnrichingFromYouTube = null,
            SpotifyId = string.Empty,
            SpotifyEpisodesQueryIsExpensive = null,
            SpotifyEpisodeCount = null,
            AppleId = null,
            AppleEpisodeCount = null
        };
    }
}
