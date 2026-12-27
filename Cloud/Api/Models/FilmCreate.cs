using RedditPodcastPoster.Catalogue.Authority;

namespace Api.Models;

/// <summary>
/// Create a film from its TMDB / IMDb identity (RPP #1413), without moving an episode.
/// Either identity ids (<see cref="TmdbId"/> / <see cref="ImdbId"/>), or the identity-prompt shape
/// (<see cref="Title"/> with <see cref="IdentityDecision"/> / <see cref="SelectedIdentityKey"/>, as Move to film).
/// </summary>
public class FilmCreateRequest
{
    public int? TmdbId { get; set; }

    /// <summary>IMDb title id, <c>tt</c> then digits.</summary>
    public string? ImdbId { get; set; }

    /// <summary>The film name. With ids it overrides the identity title; without ids it is the title to look up.</summary>
    public string? Title { get; set; }

    /// <summary>Optional publisher / distributor. Overrides the identity's publisher.</summary>
    public string? Publisher { get; set; }

    /// <summary><c>select</c>, <c>continue</c>, or <c>cancel</c> after an ambiguous-identity prompt.</summary>
    public string? IdentityDecision { get; set; }

    /// <summary>Candidate <c>key</c> when <see cref="IdentityDecision"/> is <c>select</c> (e.g. <c>tmdb:123</c>).</summary>
    public string? SelectedIdentityKey { get; set; }
}

public record FilmCreateCommand(FilmCreateRequest Request);

public enum FilmCreateStatus
{
    /// <summary>The film was created and indexed.</summary>
    Accepted,

    /// <summary>The request is invalid (no identity or title, a bad id, a name containing '/').</summary>
    BadRequest,

    /// <summary>No film matches the given TMDB / IMDb id.</summary>
    IdentityNotFound,

    /// <summary>
    /// A film already has the identity or the name (<c>FilmId</c> is that film), or the new film's name is a live
    /// <c>film/{name}</c> redirect source or could not be checked
    /// (<see cref="FilmCreateResult.RedirectKey"/> / <see cref="FilmCreateResult.Retryable"/>, #1791). Nothing was written.
    /// </summary>
    Conflict,

    /// <summary>
    /// Authority search is ambiguous; nothing was created. 200 with <c>identityDecision</c>. Re-POST with
    /// <c>identityDecision</c> + <c>selectedIdentityKey</c> (or <c>continue</c> / <c>cancel</c>).
    /// </summary>
    IdentityDecisionRequired,

    /// <summary>Curator cancelled the identity prompt; nothing was created.</summary>
    Cancelled,

    /// <summary>
    /// TMDB could not be read for an IMDb id sent alone, so nothing was written: re-send shortly (RPP #2118).
    /// </summary>
    IdentityUnavailable,

    /// <summary>A write or the search push failed. With <c>FailureIndexing</c> the film exists but is not indexed.</summary>
    Failed
}

public record FilmCreateResult(
    FilmCreateStatus Status,
    Guid? FilmId = null,
    string? Name = null,
    string? Error = null,
    bool FailureIndexing = false,
    CatalogueIdentityHold? IdentityHold = null)
{
    /// <summary>True when the refusal is transient (the redirect store could not be read): re-send shortly.</summary>
    public bool Retryable { get; init; }

    /// <summary>The live <c>film/{name}</c> redirect that blocked creating the film, and where it points (#1791).</summary>
    public string? RedirectKey { get; init; }

    public string? RedirectTarget { get; init; }
}
