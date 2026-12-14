using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.UrlSubmission.Languages;
using RedditPodcastPoster.UrlSubmission.Services;

namespace RedditPodcastPoster.UrlSubmission.Models;

/// <summary>
/// Create a news organisation or TV show from a link whose Spotify show, Apple podcast or YouTube channel has no
/// owner yet (staged submissions R2, #1211 / #1682).
/// </summary>
/// <param name="Url">The submitted link. The owner ids are always derived from it on the server (R2a).</param>
/// <param name="Kind"><see cref="CatalogueParentKind.NewsOrganisation"/> or <see cref="CatalogueParentKind.TvShow"/>.</param>
/// <param name="Name">The new parent's name (R2c). Blank falls back to the YouTube channel title when there is one.</param>
/// <param name="ClientOwnerIds">
/// Owner ids the client echoes back. They are never used: each one that is set must equal the id derived from
/// <paramref name="Url"/>, and a difference is <see cref="CreateParentFromOwnerOutcome.OwnerMismatch"/>.
/// </param>
/// <param name="ParentId">
/// A stable id for the new parent, chosen before the first attempt. A parent that already holds the owner under this
/// id and kind is the result of an earlier attempt, so a retry gets <see cref="CreateParentFromOwnerOutcome.AlreadyCreated"/>
/// instead of a conflict, and nothing is written twice. An id that already belongs to any other parent is
/// <see cref="CreateParentFromOwnerOutcome.ParentIdTaken"/>: the id is never reused or overwritten.
/// </param>
/// <param name="ChildTitle">The submitted item's title, read with the name by the language gate.</param>
/// <param name="ChildDescription">The submitted item's description, read with the name by the language gate.</param>
/// <remarks>
/// There is deliberately no field for indexing: the request cannot ask for index-all, an include-title regex or a
/// YouTube playlist (R2d-HARD, R2e).
/// </remarks>
public sealed record CreateParentFromOwnerRequest(
    Uri Url,
    CatalogueParentKind Kind,
    string? Name,
    EpisodeUrlOwnerIds? ClientOwnerIds = null,
    Guid? ParentId = null,
    string? ChildTitle = null,
    string? ChildDescription = null);

public enum CreateParentFromOwnerOutcome
{
    /// <summary>The parent was built (and saved, when the options persist).</summary>
    Created,

    /// <summary>A parent with the request's <c>ParentId</c> and kind already holds the owner: an earlier attempt.</summary>
    AlreadyCreated,

    /// <summary>The kind is not a news organisation or TV show (a news show is never created this way).</summary>
    UnsupportedKind,

    /// <summary>The link has no Spotify show, Apple podcast or YouTube channel to claim. Maps to 400.</summary>
    NoOwner,

    /// <summary>A client-echoed id differs from the one derived from the link. Maps to 400 (R2a).</summary>
    OwnerMismatch,

    /// <summary>No name was given and the link offers no channel title. Maps to 400.</summary>
    NameRequired,

    /// <summary>
    /// A podcast holds this owner (R2b), removed or not, or several do. Maps to 409 with the podcast id(s); the curator
    /// uses Move to TV show.
    /// </summary>
    PodcastOwnsOwner,

    /// <summary>Another news organisation, news show or TV show holds this owner (R2b). Maps to 409 with that parent's id.</summary>
    ParentOwnsOwner,

    /// <summary>
    /// The request's <c>ParentId</c> already belongs to a parent that this create would not be a retry of (another
    /// kind, or it no longer holds the owner). Maps to 409. Nothing is written, so the parent is never overwritten.
    /// </summary>
    ParentIdTaken,

    /// <summary>A parent already has this name, so a second one would make name lookups ambiguous. Maps to 409.</summary>
    NameTaken,

    /// <summary>The language gate needs an answer before anything is written.</summary>
    LanguageHold,

    /// <summary>The curator cancelled the language prompt. Nothing was written.</summary>
    Cancelled,

    /// <summary>The name is a live redirect source of its kind (#1792). Maps to 409. Nothing was written.</summary>
    RedirectConflict,

    /// <summary>The redirect store could not be read (#1792), so the name was not checked. Nothing was written; retry.</summary>
    RedirectCheckUnavailable
}

public sealed record CreateParentFromOwnerResult(
    CreateParentFromOwnerOutcome Outcome,
    CatalogueParentMatch? Parent = null,
    EpisodeUrlOwnerIds? OwnerIds = null,
    Guid? ConflictPodcastId = null,
    IReadOnlyList<Guid>? ConflictPodcastIds = null,
    CatalogueParentKind? ConflictParentKind = null,
    IReadOnlyList<Guid>? ConflictParentIds = null,
    CatalogueLanguageHold? LanguageHold = null,
    bool DefaultLanguageFromDetection = false,
    CatalogueNameRedirectRefusal? RedirectRefusal = null)
{
    public bool Succeeded => Outcome is CreateParentFromOwnerOutcome.Created or CreateParentFromOwnerOutcome.AlreadyCreated;
}
