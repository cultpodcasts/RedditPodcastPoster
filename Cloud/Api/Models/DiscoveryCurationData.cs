using RedditPodcastPoster.Models.Discovery;

namespace Api.Models;

/// <param name="Kind">
/// Null for a podcast; <c>NewsOrganisation</c> or <c>TvShow</c> when the matched id is a catalogue parent (a migrated
/// podcast keeps its id, so discovery results written before or after the migration resolve).
/// </param>
/// <param name="DescriptionRegex">
/// The podcast's <c>DescriptionRegex</c> (null for a catalogue parent or a podcast without one). Applied to the
/// description shown on discovery pages, only through <c>DescriptionRegexTokens.Create</c> (#1831).
/// </param>
public record DiscoveryPodcastInfo(
    string Name,
    bool IsVisible,
    int VisibleEpisodes,
    string? Kind = null,
    string? DescriptionRegex = null,
    string? DefaultSubject = null,
    string? Language = null);

public record DiscoveryCurationData(
    IEnumerable<Guid> Ids,
    IReadOnlyList<DiscoveryResult> Results,
    IReadOnlyDictionary<Guid, DiscoveryPodcastInfo> Podcasts,
    int HiddenCount,
    IReadOnlyList<DiscoveryAwaitingReview> AwaitingReview,
    IReadOnlyDictionary<Guid, Guid>? ReportIdsByResultId = null);

/// <summary>A report held by a supervised curator's submission; not curatable until a supervisor applies it.</summary>
public record DiscoveryAwaitingReview(Guid DocumentId, DateTime DiscoveryBegan, int ResultCount);
