using RedditPodcastPoster.Catalogue.Authority;

namespace Api.Models;

public enum EpisodeFilmMoveStatus
{
    Accepted,
    NotFound,
    /// <summary>
    /// A film already has the episode's id, another film already has the name, or a new film's name is a live
    /// <c>film/{name}</c> redirect source or could not be checked
    /// (<see cref="EpisodeFilmMoveResult.RedirectKey"/> / <see cref="EpisodeFilmMoveResult.Retryable"/>, #1791).
    /// </summary>
    Conflict,
    /// <summary>The title is invalid (contains '/'), or the episode is removed.</summary>
    BadRequest,
    Failed,
    /// <summary>
    /// Authority search is ambiguous; nothing was created. 200 with <c>identityDecision</c>
    /// (same shape as URL-submit / Identity-tab lookup). Re-POST with <c>identityDecision</c>
    /// + <c>selectedIdentityKey</c> (or <c>continue</c> / <c>cancel</c>).
    /// </summary>
    IdentityDecisionRequired,
    /// <summary>Curator cancelled the identity prompt; nothing was created.</summary>
    Cancelled
}

/// <param name="EmptiedNewsOrganisationId">
/// Move of a news report only: the source news organisation when the move left it with no reports, so the curator can
/// retire it (PATCH <c>newsorganisation/{id}</c> with <c>removed: true</c>). Null otherwise.
/// </param>
public record EpisodeFilmMoveResult(
    EpisodeFilmMoveStatus Status,
    Guid? FilmId = null,
    string? Name = null,
    string? Error = null,
    bool FailureIndexing = false,
    CatalogueIdentityHold? IdentityHold = null,
    Guid? EmptiedNewsOrganisationId = null)
{
    /// <summary>True when the refusal is transient (the redirect store could not be read): re-send shortly.</summary>
    public bool Retryable { get; init; }

    /// <summary>The live <c>film/{name}</c> redirect that blocked creating the film, and where it points (#1791).</summary>
    public string? RedirectKey { get; init; }

    public string? RedirectTarget { get; init; }
}
