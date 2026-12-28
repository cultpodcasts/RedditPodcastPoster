using RedditPodcastPoster.Models.Podcasts;

namespace Api.Models;

public class PodcastChangeRequest
{
    public Guid? Id { get; set; }

    public string? Name { get; set; }

    public string? Language { get; set; }

    public bool? Removed { get; set; }

    /// <summary>"" clears. Omitting leaves unchanged. Episodes denormalise as <c>publisherSearchTerms</c> (#1621).</summary>
    public string? SearchTerms { get; set; }

    /// <summary>
    /// Episode denormalises podcast search terms and removed (as <c>parentRemoved</c>).
    /// Name changes are applied separately via <see cref="PodcastChangeRequestWrapper.AllowNameChange"/>.
    /// </summary>
    public bool ChangesEpisodePodcastProjection => SearchTerms != null || Removed != null;

    public bool? IndexAllEpisodes { get; set; }

    public bool? BypassShortEpisodeChecking { get; set; }

    public bool? AlwaysPromoteAsHero { get; set; }

    /// <summary>#1872: true sets, false clears (to null). Omitted leaves the flag unchanged.</summary>
    public bool? CarriesFilms { get; set; }
    public Guid[]? DeclinedFilmIds { get; set; }

    /// <summary>When true with Removed, hourly Index still includes this podcast (#1606). False clears to null.</summary>
    public bool? IndexRemoved { get; set; }

    public Service? ReleaseAuthority { get; set; }

    public bool? UnsetReleaseAuthority { get; set; }

    public Service? PrimaryPostService { get; set; }

    public bool? UnsetPrimaryPostService { get; set; }

    public string? SpotifyId { get; set; }

    public long? AppleId { get; set; }

    public bool? NullAppleId { get; set; }

    public string? BbcSoundsBrandPid { get; set; }

    public string? YouTubePublishingDelayTimeSpan { get; set; }

    public bool? SkipEnrichingFromYouTube { get; set; }

    public string? TwitterHandle { get; set; }

    public string? BlueskyHandle { get; set; }

    public string[]? EnrichmentHashTags { get; set; }

    public string? HashTag { get; set; }

    public string? TitleRegex { get; set; }

    public string? DescriptionRegex { get; set; }

    public string? EpisodeMatchRegex { get; set; }

    public string? EpisodeIncludeTitleRegex { get; set; }

    public string? DefaultSubject { get; set; }

    public bool? IgnoreAllEpisodes { get; set; }

    public string? YouTubeChannelId { get; set; }

    public string? YouTubePlaylistId { get; set; }

    /// <summary>#1615 — same rules as news <c>additionalYouTubeChannels</c>.</summary>
    public AdditionalYouTubeChannelChange[]? AdditionalYouTubeChannels { get; set; }

    /// <summary>Older ids-only form of <see cref="AdditionalYouTubeChannels"/> (#1615).</summary>
    public string[]? AdditionalYouTubeChannelIds { get; set; }

    public bool? ClearYouTubeIndexingHints { get; set; }

    public string[]? IgnoredAssociatedSubjects { get; set; }

    public string[]? IgnoredSubjects { get; set; }

    public string[]? KnownTerms { get; set; }

    public string? MinimumDuration { get; set; }
}
