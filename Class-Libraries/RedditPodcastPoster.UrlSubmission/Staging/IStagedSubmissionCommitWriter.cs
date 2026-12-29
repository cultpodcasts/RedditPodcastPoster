using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;

namespace RedditPodcastPoster.UrlSubmission.Staging;

/// <summary>
/// The catalogue writes of one staged commit (S7). The committer has already validated the decision and
/// pre-allocated <see cref="ParentId"/> and <see cref="ChildId"/>; the writer makes every id it writes equal to them,
/// so a retry is an upsert. A new TV show or news organisation parent is created through the R2 creator (never a
/// podcast); every other write is a submit plan committed by <c>SubmitPlanCommitter</c>.
/// </summary>
public interface IStagedSubmissionCommitWriter
{
    Task<StagedCommitWriteResult> Write(StagedCommitWriteRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Attaches one more stored URL of the staged item to the item <see cref="Write"/> just wrote (#1686), through the
    /// normal submit path: a plan-only submit decides whether the URL enriches this very item, and only then is it
    /// persisted. A URL that belongs to a different item is a <see cref="StagedSubmissionUrlOutcome.Conflict"/>, a URL
    /// that matches nothing is <see cref="StagedSubmissionUrlOutcome.NotMatched"/> (never created as a second item), and
    /// a refused or throwing submit is <see cref="StagedSubmissionUrlOutcome.Failed"/>; none of them undoes the commit.
    /// </summary>
    Task<StagedSubmissionCommitUrl> AttachUrl(
        StagedCommitWriteRequest request,
        Uri url,
        CancellationToken cancellationToken = default);
}

/// <param name="ParentId">The existing parent's id, or the pre-allocated id of a new parent. <c>null</c> for a film.</param>
/// <param name="NewParent">True when the commit creates the parent.</param>
/// <param name="ChildId">The pre-allocated id of the playable (or of the film).</param>
public sealed record StagedCommitWriteRequest(
    Uri Url,
    IndexingContext IndexingContext,
    StagedSubmissionDecision Decision,
    Guid? ParentId,
    bool NewParent,
    Guid ChildId,
    string? ChildTitle,
    string? ChildDescription,
    string? NewParentName,
    StagedSubmissionChoices? Choices = null);

public enum StagedCommitWriteOutcome
{
    /// <summary>The child (and a new parent, when there was one) was written.</summary>
    Written = 0,

    /// <summary>Refused. When <see cref="StagedCommitWriteResult.ParentCreated"/> is false nothing was written.</summary>
    Rejected,

    /// <summary>The catalogue already holds the child: no write, link in <see cref="StagedCommitWriteResult.ExistingId"/>.</summary>
    AlreadyExists
}

/// <param name="ParentCreated">
/// True when this commit created the parent (or re-claimed it under its pre-allocated id on a retry). A refused commit
/// with a created parent keeps its lease so a retry resumes under the same ids.
/// </param>
public sealed record StagedCommitWriteResult(
    StagedCommitWriteOutcome Outcome,
    bool ParentCreated = false,
    Guid? ExistingId = null,
    string? Message = null,
    Guid? ClaimantId = null,
    StagedSubmissionClaimantKind? ClaimantKind = null)
{
    public static StagedCommitWriteResult Written(bool parentCreated) =>
        new(StagedCommitWriteOutcome.Written, parentCreated);

    public static StagedCommitWriteResult Rejected(string? message, bool parentCreated = false) =>
        new(StagedCommitWriteOutcome.Rejected, parentCreated, Message: message);

    /// <summary>A claimed-owner refusal (#1861): the one podcast or parent that already holds the owner, so the client can link to it.</summary>
    public static StagedCommitWriteResult RejectedClaimedOwner(string? message, Guid claimantId, StagedSubmissionClaimantKind claimantKind) =>
        new(StagedCommitWriteOutcome.Rejected, false, Message: message, ClaimantId: claimantId, ClaimantKind: claimantKind);

    public static StagedCommitWriteResult Exists(Guid existingId, bool parentCreated = false) =>
        new(StagedCommitWriteOutcome.AlreadyExists, parentCreated, existingId);
}
