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

    /// <summary>
    /// Stages one discovery result (S9, #1686): the same plan, guess and gates as <see cref="Stage"/>, built from the
    /// first URL, with every URL of the result (Spotify, Apple, YouTube) on the one document, <c>source: Discovery</c>
    /// and the discovery result id kept. An active staged item for any of the URLs is a duplicate. With the flag off it
    /// is the immediate submit of the first URL.
    /// </summary>
    Task<StageOutcome> StageDiscovery(
        Guid discoveryResultId,
        IReadOnlyList<Uri> urls,
        StagedSubmissionSubmitter submitter,
        IndexingContext indexingContext,
        SubmitOptions submitOptions,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Promotes one signed-out queue URL (#2019): the same plan, guess and gates as <see cref="Stage"/>, with
    /// <c>source: SignedOutQueue</c>. It never runs the persisting submit: a link already in the catalogue, including one
    /// a submit would enrich, is <see cref="StageOutcomeKind.AlreadyInCatalogue"/>. With the flag off it is
    /// <see cref="StageOutcomeKind.Disabled"/> and nothing is called.
    /// </summary>
    Task<StageOutcome> StagePromoted(
        Uri url,
        StagedSubmissionSubmitter submitter,
        IndexingContext indexingContext,
        SubmitOptions submitOptions,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// What <see cref="StagePromoted"/> would do with this URL, and what the link is (#2172). The same checks, plan-only:
    /// it writes nothing. A link whose details cannot be read says so; it never throws for one.
    /// </summary>
    Task<PromotePreview> PreviewPromoted(
        Uri url,
        StagedSubmissionSubmitter submitter,
        IndexingContext indexingContext,
        SubmitOptions submitOptions,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// A full curator added this link with their own submit (#2339): closes every waiting item for it (Staged or
    /// AwaitingSupervisorReview) that is not already their own unsupervised one. A Committing item is left alone: it is
    /// already being added. Best effort: a failure is logged and never undoes the submit.
    /// </summary>
    Task SupersedeWaiting(Uri url, string curatorSubject, CancellationToken cancellationToken = default);

    Task<StagedSubmission?> Get(Guid id, CancellationToken cancellationToken = default);

    /// <param name="state">When set, only items in this state.</param>
    /// <param name="submitterSubject">When set, only items this subject staged ("mine").</param>
    Task<IReadOnlyList<StagedSubmission>> List(
        StagedSubmissionState? state,
        string? submitterSubject,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Discards an active item, storing the reason when one is given; the item then lives for the finished 7-day ttl. Only the submitter, or a
    /// curator for another submitter's item, may discard: anyone else gets <see cref="DiscardOutcome.NotFound"/>, so the
    /// existence of another subject's item is not revealed (#1699). The actor is recorded on the item.
    /// </summary>
    Task<DiscardOutcome> Discard(
        Guid id, string? reason, StagedSubmissionActor actor, CancellationToken cancellationToken = default);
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
    Rejected,

    /// <summary>Promote only: the link is already in the catalogue, or its owner is removed. Nothing was written.</summary>
    AlreadyInCatalogue,

    /// <summary>Promote only: another request holds the staging claim. Nothing was staged; try again.</summary>
    Busy,

    /// <summary>Promote only: submitStaging is off. Nothing was called or written.</summary>
    Disabled
}

/// <param name="Kind">What happened.</param>
/// <param name="StagedSubmissionId">The staged document's id for <see cref="StageOutcomeKind.Staged"/>, <see cref="StageOutcomeKind.AlreadyStaged"/> and <see cref="StageOutcomeKind.StagedByOther"/>. The submitter is not exposed. The caller GETs the document; a command returns the id only.</param>
/// <param name="ImmediateResult">The persisting submit result for <see cref="StageOutcomeKind.Immediate"/>.</param>
/// <param name="RejectionMessage">Shown to the submitter for <see cref="StageOutcomeKind.Rejected"/>.</param>
/// <param name="Guess">The stored guess (kind and confidence) of the staged document for the three staged kinds, so a caller that acknowledges the stage needs no second read (#1813). Null otherwise.</param>
/// <param name="RejectionContentKind">The content kind a rejection is about, when known (a BBC News page is a <c>NewsReport</c>), so the stage path rejects with the same body as the immediate submit (#1813).</param>
public sealed record StageOutcome(
    StageOutcomeKind Kind,
    Guid? StagedSubmissionId = null,
    SubmitResult? ImmediateResult = null,
    string? RejectionMessage = null,
    StagedSubmissionGuess? Guess = null,
    string? RejectionContentKind = null)
{
    public static StageOutcome Staged(Guid stagedSubmissionId, StagedSubmissionGuess? guess = null) =>
        new(StageOutcomeKind.Staged, stagedSubmissionId, Guess: guess);

    public static StageOutcome AlreadyStaged(Guid stagedSubmissionId, StagedSubmissionGuess? guess = null) =>
        new(StageOutcomeKind.AlreadyStaged, stagedSubmissionId, Guess: guess);

    public static StageOutcome ByOther(Guid stagedSubmissionId, StagedSubmissionGuess? guess = null) =>
        new(StageOutcomeKind.StagedByOther, stagedSubmissionId, Guess: guess);

    public static StageOutcome Immediate(SubmitResult result) => new(StageOutcomeKind.Immediate, ImmediateResult: result);

    public static StageOutcome Rejected(string? message, string? contentKind = null) =>
        new(StageOutcomeKind.Rejected, RejectionMessage: message, RejectionContentKind: contentKind);
}

public enum DiscardOutcome
{
    Discarded = 0,
    NotFound,

    /// <summary>The item is already Committed or Discarded.</summary>
    AlreadyFinished,

    /// <summary>The item changed while it was being discarded; read it again.</summary>
    Conflict,

    /// <summary>The caller sees the item but it is for the submitter's supervisor or an admin to discard.</summary>
    NotPermitted
}

/// <summary>
/// Who is acting on a staged item: their Auth0 subject, whether they act on any subject's items as a curator, and
/// whether they are a supervisor or admin.
/// </summary>
public sealed record StagedSubmissionActor(
    string Subject, bool IsCurator, bool IsSupervisor = false, bool IsAdmin = false);
