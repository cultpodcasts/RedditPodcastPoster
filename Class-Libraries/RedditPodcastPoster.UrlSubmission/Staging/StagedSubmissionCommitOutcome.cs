using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.StagedSubmissions;

namespace RedditPodcastPoster.UrlSubmission.Staging;

public enum StagedCommitOutcomeKind
{
    /// <summary>The catalogue documents were written and the staged item is Committed.</summary>
    Committed = 0,

    /// <summary>The item was already Committed; a retry writes nothing and returns the same ids.</summary>
    AlreadyCommitted,

    /// <summary>The catalogue already holds this URL (re-check) or a commit found it at write time. Discarded with a link.</summary>
    AlreadyExists,

    /// <summary>The curator answered the language or identity gate with cancel. Nothing was written.</summary>
    Cancelled,

    /// <summary>A SupervisedCurator's Add stored the decisions; a supervisor approves, returns or discards.</summary>
    AwaitingSupervisorReview,

    /// <summary>A supervisor sent the item back to Staged. Nothing was written.</summary>
    Returned,

    NotFound,

    /// <summary>The ETag no longer matches, or another writer changed the item first. Read it again.</summary>
    Conflict,

    /// <summary>Another commit holds a fresh Committing lease (under five minutes old). Retry after it expires.</summary>
    InProgress,

    /// <summary>The item is not in a state this action accepts.</summary>
    NotStaged,

    /// <summary>The caller is not allowed to take this action on the item (supervisor or submitter check).</summary>
    NotPermitted,

    /// <summary>A language or identity gate needs an answer before commit.</summary>
    DecisionRequired,

    /// <summary>The kind, parent or gate answer does not fit the URL or the stored scrape.</summary>
    InvalidDecision,

    /// <summary>The existing parent is not in the catalogue.</summary>
    ParentNotFound,

    /// <summary>The existing parent is removed.</summary>
    ParentRemoved,

    /// <summary>The writer refused the commit (a business rule). Nothing new is written; the item returns to Staged.</summary>
    Rejected,

    /// <summary>A return needs a non-blank reason.</summary>
    ReasonRequired,

    /// <summary>submitStaging is off, so a supervised Add (#1849) and a supervisor approve or return do nothing (a full curator's commit and discard ignore the flag, #1844).</summary>
    Disabled,

    /// <summary>A bulk approve spent its time budget before reaching this item. Nothing was done to it: resend the same ETag.</summary>
    NotAttempted
}

/// <summary>
/// The command outcome of a staged commit (CQRS, cultpodcasts/RedditPodcastPoster#1211): the outcome, the kind and the
/// ids written, and whether a new parent was created. It never carries the staged document; the caller GETs it.
/// </summary>
/// <param name="Message">A reason for a refusal, for the curator. Not a read model.</param>
/// <param name="Urls">
/// One outcome per stored URL other than the submitted one (#1686): attached, conflict, not matched or failed. A URL that
/// is not attached never undoes the commit. <c>null</c> when the item had no other URL.
/// </param>
/// <param name="ClaimantId">
/// On a claimed-owner refusal (#1861): the id of the one podcast or parent that already holds the owner. <c>null</c>
/// otherwise, and when several hold it.
/// </param>
/// <param name="ClaimantKind">What <paramref name="ClaimantId"/> is. <c>null</c> when there is no claimant id.</param>
public sealed record StagedCommitOutcome(
    StagedCommitOutcomeKind Outcome,
    ContentKind? Kind = null,
    Guid? ParentId = null,
    Guid? ChildId = null,
    bool ParentCreated = false,
    string? Message = null,
    IReadOnlyList<StagedSubmissionCommitUrl>? Urls = null,
    Guid? ClaimantId = null,
    StagedSubmissionClaimantKind? ClaimantKind = null)
{
    public static StagedCommitOutcome Of(StagedCommitOutcomeKind outcome, string? message = null) =>
        new(outcome, Message: message);
}
