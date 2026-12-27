namespace Api.Models;

public enum EpisodeTvShowMoveStatus
{
    Accepted,
    /// <summary>The podcast, the episode, or the TV show does not exist.</summary>
    NotFound,
    /// <summary>
    /// Several TV shows have the name, the episode id is already a TV episode of another show or a film, or a new
    /// show's name is a live <c>tv/{name}</c> redirect source or could not be checked
    /// (<see cref="EpisodeTvShowMoveResult.RedirectKey"/> / <see cref="EpisodeTvShowMoveResult.Retryable"/>, #1790).
    /// </summary>
    Conflict,
    /// <summary>The request is invalid, the episode is removed, or the TV show is removed.</summary>
    BadRequest,
    Failed
}

/// <param name="EmptiedNewsOrganisationId">
/// Move of a news report only: the source news organisation when the move left it with no reports, so the curator can
/// retire it (PATCH <c>newsorganisation/{id}</c> with <c>removed: true</c>). Null otherwise.
/// </param>
public record EpisodeTvShowMoveResult(
    EpisodeTvShowMoveStatus Status,
    Guid? TvShowId = null,
    string? TvShowName = null,
    Guid? EpisodeId = null,
    bool CreatedShow = false,
    string? Error = null,
    bool FailureIndexing = false,
    Guid? EmptiedNewsOrganisationId = null)
{
    /// <summary>True when the refusal is transient (the redirect store could not be read): re-send shortly.</summary>
    public bool Retryable { get; init; }

    /// <summary>The live <c>tv/{name}</c> redirect that blocked creating the show, and where it points (#1790).</summary>
    public string? RedirectKey { get; init; }

    public string? RedirectTarget { get; init; }
}
