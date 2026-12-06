using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.Episodes.Matching.Candidates;

/// <summary>
/// Platform-agnostic description of the episode being looked up in an audio catalogue (Spotify, Apple, …).
/// Every platform adapter maps its request to this record so planning, candidate sourcing and matching are identical.
/// </summary>
public sealed record CatalogueLookup(
    string PodcastName,
    string Title,
    DateTime? Released,
    TimeSpan? Length,
    Service? ReleaseAuthority = null,
    bool EnrichingYouTubeDiscoveredEpisode = false,
    string? Description = null,
    string? DefaultSubject = null,
    IReadOnlyList<string>? IgnoredSubjects = null,
    string? Language = null,
    TimeSpan? YouTubePublishingDelay = null,
    string? DescriptionRegex = null)
{
    /// <summary>
    /// The podcast's <c>episodeMatchRegex</c> (#1675). When it extracts an <c>episodematch</c> from both titles, a different
    /// number is a different episode; the catalogue matcher drops those candidates.
    /// </summary>
    public string? EpisodeMatchRegex { get; init; }

    /// <summary>Use-case doing the lookup (from <c>IndexingContext.LookupFlow</c>).</summary>
    public EpisodeLookupFlow Flow { get; init; } = EpisodeLookupFlow.Submit;

    /// <summary>Start of the caller's date window (<c>IndexingContext.ReleasedSince</c>), when it has one.</summary>
    public DateTime? WindowStart { get; init; }

    /// <summary>
    /// Show size stored on the podcast for this platform (<c>spotifyEpisodeCount</c> / <c>appleEpisodeCount</c>).
    /// Null means unknown, which the planner treats as large unless the source can count it cheaply.
    /// </summary>
    public int? ShowEpisodeCount { get; init; }

    /// <summary>
    /// Unshifted YouTube publish of the probe when it comes from YouTube (<see cref="Released"/> may have been
    /// moved by the publishing delay). The catalogue scorer uses it so audio published the same calendar day as
    /// the video still counts as same-day when the delay pushes the expected audio release across midnight.
    /// </summary>
    public DateTime? YouTubePublished { get; init; }

    /// <summary>
    /// Podcast id for Index miss memory (#1558). Required with <see cref="EpisodeId"/> to record or clear a miss.
    /// </summary>
    public Guid? PodcastId { get; init; }

    /// <summary>
    /// Episode id for Index miss memory (#1558). Submit/discovery/enrich leave this null so misses are never skipped.
    /// </summary>
    public Guid? EpisodeId { get; init; }

    /// <summary>
    /// Remembered Index misses from the podcast's <see cref="EpisodeLookupMisses"/> document for the fingerprint
    /// skip check (#1558).
    /// </summary>
    public IReadOnlyList<EpisodeLookupMiss>? KnownMisses { get; init; }

    /// <summary>
    /// Duration-aware matching applies when the probe has a length and comes from YouTube
    /// (YouTube release authority or YouTube-discovered enrichment), because YouTube and audio releases
    /// lag each other and titles are often edited. Otherwise audio-to-audio lookups match by release date.
    /// </summary>
    public bool UsesLengthStrategy =>
        Length is { } length && length > TimeSpan.Zero &&
        (ReleaseAuthority == Service.YouTube || EnrichingYouTubeDiscoveredEpisode);
}
