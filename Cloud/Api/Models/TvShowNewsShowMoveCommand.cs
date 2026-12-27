namespace Api.Models;

/// <summary>
/// POST tvshow/{tvShowId}/newsshow (#1644, Panorama path): migrate a TV show and its TV episodes into a news show
/// and news reports, preserving playable GUIDs and moving the search content kind from TvShowEpisode to NewsReport.
/// The news show is created under <see cref="NewsOrganisationId"/> with <see cref="NewsShowName"/> (default: the TV
/// show's name), keeps the TV show's discovery <c>indexing</c>, and takes the TV show's <c>latestReleased</c> from
/// its newest episode. Re-sending resumes: a news report with the episode id while the TV episode row still exists
/// is the interrupted move.
/// </summary>
/// <param name="TvShowId">The TV show to migrate.</param>
/// <param name="NewsOrganisationId">The news organisation the new news show belongs to.</param>
/// <param name="NewsShowName">The news show's name, or null to reuse the TV show's name.</param>
public record TvShowNewsShowMoveCommand(
    Guid TvShowId,
    Guid NewsOrganisationId,
    string? NewsShowName);

public enum TvShowNewsShowMoveStatus
{
    Accepted,

    /// <summary>The TV show (or its target news organisation) does not exist.</summary>
    NotFound,

    /// <summary>
    /// A news show with the name already exists, an id is already a news report or a film, or the target
    /// organisation is removed. Nothing written.
    /// </summary>
    Conflict,

    /// <summary>Invalid request: no target organisation, or an empty news show name.</summary>
    BadRequest,

    /// <summary>A write or the search swap failed. Source rows are kept; re-send to resume.</summary>
    Failed
}

/// <summary>Command outcome of a TV show → news show migration.</summary>
public record TvShowNewsShowMoveResult(
    TvShowNewsShowMoveStatus Status,
    Guid? TvShowId = null,
    Guid? NewsShowId = null,
    string? NewsShowName = null,
    IReadOnlyList<Guid>? MovedReportIds = null,
    string? Error = null)
{
    public bool Retryable { get; init; }
}
