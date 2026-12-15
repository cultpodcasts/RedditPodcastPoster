using RedditPodcastPoster.Models.TvShows;

namespace RedditPodcastPoster.Catalogue.TvShows;

/// <summary>How an upstream episode was matched to a stored one. Ordered strongest first.</summary>
public enum TvEpisodeMatchKind
{
    TvdbId,
    TmdbId,
    ImdbId,
    SeasonAndEpisodeNumber,
    TitleAndAirDate
}

public enum TvShowEpisodeListDiffStatus
{
    /// <summary>The upstream list was read and diffed; <see cref="TvShowEpisodeListDiffReport.Missing"/> is authoritative.</summary>
    Completed,

    /// <summary>The show has no TheTVDB series id, so there is nothing to diff against.</summary>
    SkippedNoTvdbId,

    /// <summary>The show is removed; a removed show never gains episodes.</summary>
    SkippedShowRemoved,

    /// <summary>
    /// TheTVDB returned no episodes (an unknown or deleted series answers 404, which the client maps to an empty list,
    /// and a series past the client's page cap is truncated). <see cref="TvShowEpisodeListDiffReport.Missing"/> is
    /// empty and means nothing: it is not "nothing is missing".
    /// </summary>
    UpstreamEmpty,

    /// <summary>The upstream read failed. <see cref="TvShowEpisodeListDiffReport.Missing"/> is empty and means nothing.</summary>
    UpstreamFailed
}

/// <summary>
/// The projection of a stored TV episode that the diff matches on. Season and episode number are nullable because
/// <see cref="TvShowEpisode"/> does not store them today (RPP #1673 slice a); the matcher uses them when present.
/// </summary>
public sealed record StoredTvEpisode(
    Guid Id,
    string Title,
    DateOnly? ReleaseDate,
    long? TvdbId,
    int? TmdbId,
    string? ImdbId,
    int? SeasonNumber,
    int? EpisodeNumber,
    bool Removed,
    bool Ignored)
{
    public static StoredTvEpisode From(TvShowEpisode episode) => new(
        episode.Id,
        episode.Title,
        episode.Release?.Date,
        episode.TvdbId,
        episode.TmdbId,
        episode.ImdbId,
        SeasonNumber: null,
        EpisodeNumber: null,
        episode.Removed,
        episode.Ignored);
}

/// <summary>An episode that exists upstream, has aired, and is neither stored nor already staged.</summary>
public sealed record MissingUpstreamEpisode(
    long TvdbEpisodeId,
    int? SeasonNumber,
    int? EpisodeNumber,
    string Title,
    DateOnly AirDate,
    int? TmdbEpisodeId,
    string? ImdbId,
    bool IsSpecial,
    string ClaimKey);

/// <summary>An upstream episode that matched a stored row, and how.</summary>
public sealed record MatchedUpstreamEpisode(
    long TvdbEpisodeId,
    Guid StoredEpisodeId,
    TvEpisodeMatchKind MatchKind,
    bool StoredRemovedOrIgnored);

public sealed record TvShowEpisodeListDiffOptions
{
    /// <summary>Report season 0 (specials) as candidates. Off by default; they are counted either way.</summary>
    public bool IncludeSpecials { get; init; }

    /// <summary>
    /// Claim keys (<see cref="TvShowEpisodeListDiffer.ClaimKeyFor"/>) that a staged submission already holds. Staged
    /// episodes are not reported as missing. Empty until the EpisodeList staged source exists (slice b).
    /// </summary>
    public IReadOnlySet<string> StagedClaimKeys { get; init; } = new HashSet<string>();
}

/// <summary>The dry-run artefact for one show. Nothing in it has been written anywhere.</summary>
public sealed record TvShowEpisodeListDiffReport(
    Guid TvShowId,
    string TvShowName,
    long? TvdbSeriesId,
    TvShowEpisodeListDiffStatus Status,
    string? Error,
    int StoredCount,
    int UpstreamCount,
    IReadOnlyList<MatchedUpstreamEpisode> Matched,
    IReadOnlyList<MissingUpstreamEpisode> Missing,
    int NotYetAiredCount,
    int UndatedCount,
    int SpecialsSkippedCount,
    int AlreadyStagedCount)
{
    /// <summary>True only when the upstream list was read and non-empty, so <see cref="Missing"/> is authoritative.</summary>
    public bool IsComplete => Status == TvShowEpisodeListDiffStatus.Completed;

    public static TvShowEpisodeListDiffReport Skipped(
        TvShow show,
        TvShowEpisodeListDiffStatus status,
        string reason) =>
        new(show.Id, show.Name, show.TvdbId, status, reason, 0, 0, [], [], 0, 0, 0, 0);
}
