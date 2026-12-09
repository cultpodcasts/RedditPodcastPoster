using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;

namespace RedditPodcastPoster.UrlSubmission.Staging;

/// <summary>
/// Commits a staged submit (cultpodcasts/RedditPodcastPoster#1211 / S7, proposal §3.5). Every method returns a command
/// outcome (<see cref="StagedCommitOutcome"/>), never the staged document. Nothing here runs unless
/// <see cref="SubmitStagingOptions.Enabled"/> is on.
/// </summary>
public interface IStagedSubmissionCommitter
{
    /// <summary>
    /// Commits a Staged item with the curator's decision (or the decision already stored by a supervised Add). A
    /// <c>Committing</c> item older than five minutes resumes under its pre-allocated ids.
    /// </summary>
    Task<StagedCommitOutcome> Commit(
        Guid id,
        string? etag,
        StagedSubmissionDecision? decision,
        string actorSubject,
        IndexingContext indexingContext,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// A SupervisedCurator's Add: stores the chosen kind, parent and edits and moves a Staged item to
    /// AwaitingSupervisorReview. The submitter must be the supervised curator who staged it.
    /// </summary>
    Task<StagedCommitOutcome> SubmitForSupervisorReview(
        Guid id,
        string? etag,
        string submitterSubject,
        StagedSubmissionDecision decision,
        IReadOnlyList<string>? supervisorSubjects,
        CancellationToken cancellationToken = default);

    /// <summary>A supervisor approves: runs the normal commit with the stored decision.</summary>
    Task<StagedCommitOutcome> ApproveSupervisorReview(
        Guid id,
        string? etag,
        string approverSubject,
        IndexingContext indexingContext,
        CancellationToken cancellationToken = default);

    /// <summary>A supervisor sends the item back to Staged, clearing the stored decision.</summary>
    Task<StagedCommitOutcome> ReturnSupervisorReview(
        Guid id,
        string? etag,
        string approverSubject,
        string reason,
        CancellationToken cancellationToken = default);
}
