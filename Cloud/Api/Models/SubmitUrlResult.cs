using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Staging;

namespace Api.Models;

public enum SubmitUrlStatus
{
    Ok,
    PodcastNotFound,
    Conflict,
    Failed,
    Rejected,
    RequiresCurator,
    /// <summary>The request itself is invalid (e.g. parent and podcast fields together); 400 with a message.</summary>
    BadRequest,
    /// <summary>The <c>parentId</c> is not a row of <c>parentKind</c>; 404.</summary>
    ParentNotFound,

    /// <summary>Detected language is not supported yet; nothing was created. 200 with <c>languageDecision</c>.</summary>
    LanguageDecisionRequired,

    /// <summary>Authority search is ambiguous; nothing was created. 200 with <c>identityDecision</c>.</summary>
    IdentityDecisionRequired,

    /// <summary>The caller chose cancel; nothing was created.</summary>
    Cancelled,

    /// <summary>
    /// The URL matches a stored episode that has a different link for that service (#1416); nothing was written.
    /// 200 with <c>serviceLinkConflict</c>.
    /// </summary>
    ServiceLinkConflictDecisionRequired,

    /// <summary>The name the submit would create is a live redirect source (#1792); nothing was written. 409.</summary>
    RedirectConflict,
    /// <summary>Another film already holds the name of the film the submit would create; nothing was written (409).</summary>
    FilmNameConflict,

    /// <summary>The redirect store could not be read (#1792); nothing was written. 503, retryable.</summary>
    RedirectCheckUnavailable,

    /// <summary>
    /// <c>X-Submit-Staging</c> with <c>submitStaging:Enabled</c>: the link is staged (or already staged for the caller, or
    /// for another subject when the caller is a curator); nothing was written to a catalogue container (#1813). 200 with
    /// <c>{ staged: { id, kind, confidence } }</c> only.
    /// </summary>
    Staged,

    /// <summary>
    /// The link is already staged by another subject and the caller cannot read that item (#1813). 409 with a message and
    /// no id.
    /// </summary>
    AlreadyAwaitingReview
}

public record SubmitUrlResult(
    SubmitUrlStatus Status,
    SubmitResult? Result = null,
    string? Message = null,
    IEnumerable<Guid>? AmbiguousPodcasts = null,
    string? ContentKind = null,
    string? ParentName = null,
    StageOutcome? Staged = null);
