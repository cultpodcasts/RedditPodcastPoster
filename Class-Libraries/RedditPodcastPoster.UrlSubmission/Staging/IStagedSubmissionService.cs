using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Models;

namespace RedditPodcastPoster.UrlSubmission.Staging;

/// <summary>
/// Staged submits (#1211 / S6, proposal §3.4 and §3.6). <see cref="Stage"/> runs the S4 plan and the S3 guess and
/// writes a <see cref="StagedSubmission"/> instead of persisting; it never writes a catalogue container. Get, list
/// and discard work on the staged documents only.
/// </summary>
public interface IStagedSubmissionService
{
    Task<StageOutcome> Stage(
        Uri url,
        StagedSubmissionSubmitter submitter,
        IndexingContext indexingContext,
        SubmitOptions submitOptions,
        CancellationToken cancellationToken = default);

    Task<StagedSubmission?> Get(Guid id, CancellationToken cancellationToken = default);

    /// <param name="state">When set, only items in this state.</param>
    /// <param name="submitterSubject">When set, only items this subject staged ("mine").</param>
    Task<IReadOnlyList<StagedSubmission>> List(
        StagedSubmissionState? state,
        string? submitterSubject,
        CancellationToken cancellationToken = default);

    /// <summary>Discards an active item with a reason; the item then lives for the finished 7-day ttl.</summary>
    Task<DiscardOutcome> Discard(Guid id, string reason, CancellationToken cancellationToken = default);
}

public enum StageOutcomeKind
{
    /// <summary>A new staged document was written.</summary>
    Staged = 0,

    /// <summary>An active staged document for the same URL exists and the same submitter made this call (idempotent).</summary>
    AlreadyStaged,

    /// <summary>An active staged document for the same URL exists and another submitter holds it.</summary>
    StagedByOther,

    /// <summary>Enrich, already-exists or removed: the immediate result, as today. Nothing was staged.</summary>
    Immediate,

    /// <summary>Rejected on the stage path (BBC news page, Netflix series hub, or a rejecting guess). Nothing was staged.</summary>
    Rejected
}

/// <param name="Kind">What happened.</param>
/// <param name="Submission">The staged document for <see cref="StageOutcomeKind.Staged"/> and <see cref="StageOutcomeKind.AlreadyStaged"/>; null otherwise.</param>
/// <param name="StagedSubmissionId">The existing document's id for <see cref="StageOutcomeKind.StagedByOther"/>. The submitter is not exposed.</param>
/// <param name="ImmediateResult">The persisting submit result for <see cref="StageOutcomeKind.Immediate"/>.</param>
/// <param name="RejectionMessage">Shown to the submitter for <see cref="StageOutcomeKind.Rejected"/>.</param>
public sealed record StageOutcome(
    StageOutcomeKind Kind,
    StagedSubmission? Submission = null,
    Guid? StagedSubmissionId = null,
    SubmitResult? ImmediateResult = null,
    string? RejectionMessage = null)
{
    public static StageOutcome Staged(StagedSubmission submission) => new(StageOutcomeKind.Staged, submission);

    public static StageOutcome AlreadyStaged(StagedSubmission submission) =>
        new(StageOutcomeKind.AlreadyStaged, submission);

    public static StageOutcome ByOther(Guid stagedSubmissionId) =>
        new(StageOutcomeKind.StagedByOther, StagedSubmissionId: stagedSubmissionId);

    public static StageOutcome Immediate(SubmitResult result) => new(StageOutcomeKind.Immediate, ImmediateResult: result);

    public static StageOutcome Rejected(string? message) => new(StageOutcomeKind.Rejected, RejectionMessage: message);
}

public enum DiscardOutcome
{
    Discarded = 0,
    NotFound,

    /// <summary>The item is already Committed or Discarded.</summary>
    AlreadyFinished,

    /// <summary>A discard needs a non-blank reason.</summary>
    ReasonRequired,

    /// <summary>The item changed while it was being discarded; read it again.</summary>
    Conflict
}
