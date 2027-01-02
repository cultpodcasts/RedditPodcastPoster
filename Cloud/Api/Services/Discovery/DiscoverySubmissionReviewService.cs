using Api.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.UrlSubmission.Staging;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace Api.Services.Discovery;

public class DiscoverySubmissionReviewService(
    IDiscoverySubmissionsRepository discoverySubmissionsRepository,
    IDiscoveryResultsService discoveryResultsService,
    IDiscoveryResultsRepository discoveryResultsRepository,
    IDiscoveryCurationSubmitService discoveryCurationSubmitService,
    IDiscoverySubmissionIngestedEpisodes ingestedEpisodes,
    IDiscoverySubmissionApplyQueue applyQueue,
    IOptions<SubmitStagingOptions> submitStagingOptions,
    TimeProvider timeProvider,
    ILogger<DiscoverySubmissionReviewService> logger) : IDiscoverySubmissionReviewService
{
    /// <summary>#1909: the HTTP 409 message when a kind select names a film that holds a different Spotify / Apple link; the outcome carries the link.</summary>
    public const string FilmLinkConflictMessage =
        "A selected film already holds a different link for this item; nothing was attached. See the item errors for the conflicting link.";

    public const string ReviewSavedAction = "ReviewSaved";
    public const string ApplyStartedAction = "ApplyStarted";
    public const string AppliedAction = "Applied";
    public const string ApplyFailedAction = "ApplyFailed";
    public const string ApplyConflictAction = "ApplyConflict";
    public const string PartiallyAppliedAction = "PartiallyApplied";
    public const string RetryStartedAction = "RetryStarted";
    public const string ItemsAbandonedAction = "ItemsAbandoned";
    public const string ReleaseStartedAction = "ReleaseStarted";
    public const string ReleasedAction = "Released";
    public const string StateChangedAction = "StateChanged";
    public const string ApplyQueueFailedAction = "ApplyQueueFailed";
    public const string ApplyInterruptedAction = "ApplyInterrupted";
    public const string ConvertStartedAction = "ConvertStarted";
    public const string ConvertedAction = "ConvertedToStaged";
    public const string ConvertFailedAction = "ConvertFailed";
    public const string ConvertedReason = "Converted to staged items.";
    public const string ConvertDisabledMessage = "Nothing was converted: submitStaging is off.";
    public const string ConvertIncompleteMessage =
        "Not every pick could be staged, so the reports are still held. Convert again.";

    public const string QueuedMessage =
        "Queued: the results are being created in the background. Reload or keep this page open to see the outcome.";

    public const string QueueFailedMessage =
        "The apply could not be queued; nothing was created. Try again.";

    public const string NotHeldByMessage =
        "The submission is no longer held by this queued operation (it finished, or an admin changed its state).";
    public const int MaxCommentLength = 4000;

    public async Task<DiscoverySubmissionQueryResult<DiscoverySubmissionList>> List(SupervisionCaller caller,
        CancellationToken c)
    {
        try
        {
            if (caller.CanSuperviseAny)
            {
                var queue = (await discoverySubmissionsRepository.GetByStatus(DiscoverySubmissionStatus.Pending, c)
                        .ToListAsync(c))
                    .Concat(await discoverySubmissionsRepository.GetByStatus(DiscoverySubmissionStatus.ApplyFailed, c)
                        .ToListAsync(c))
                    .Concat(await discoverySubmissionsRepository
                        .GetByStatus(DiscoverySubmissionStatus.PartiallyApplied, c).ToListAsync(c))
                    .Concat(await discoverySubmissionsRepository
                        .GetByStatus(DiscoverySubmissionStatus.Applying, c).ToListAsync(c))
                    .Where(x => DiscoverySubmissionRules.CanReview(caller, x))
                    .OrderBy(x => x.SubmittedAt)
                    .ToArray();
                return new(DiscoverySubmissionQueryStatus.Ok,
                    new DiscoverySubmissionList(queue, queue.Length, true));
            }

            var own = (await discoverySubmissionsRepository.GetBySubmitter(caller.Subject, c).ToListAsync(c))
                .OrderByDescending(x => x.SubmittedAt)
                .ToArray();
            return new(DiscoverySubmissionQueryStatus.Ok,
                new DiscoverySubmissionList(own, own.Count(x => x.Status == DiscoverySubmissionStatus.Pending), false));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failure listing discovery submissions.");
            return new(DiscoverySubmissionQueryStatus.Failed);
        }
    }

    public async Task<DiscoverySubmissionQueryResult<DiscoverySubmissionDetail>> Get(Guid submissionId,
        SupervisionCaller caller, CancellationToken c)
    {
        try
        {
            var submission = await discoverySubmissionsRepository.GetById(submissionId, c);
            if (submission == null)
            {
                return new(DiscoverySubmissionQueryStatus.NotFound);
            }

            if (!DiscoverySubmissionRules.CanView(caller, submission))
            {
                return new(DiscoverySubmissionQueryStatus.Forbidden);
            }

            var reports = await discoveryResultsService.GetDocuments(submission.DiscoveryResultsDocumentIds);
            var podcasts = await discoveryResultsService.GetPodcastInfo(reports.SelectMany(x => x.DiscoveryResults), c);
            // Applied by hand (Change state) records no outcomes: show what was ingested anyway. In memory only.
            if (await ingestedEpisodes.ResolveMissingOutcomes(submission, reports, c) is { Length: > 0 } recovered)
            {
                submission.ItemOutcomes = recovered;
            }

            return new(DiscoverySubmissionQueryStatus.Ok,
                new DiscoverySubmissionDetail(submission, reports, podcasts,
                    DiscoverySubmissionRules.CanReview(caller, submission) &&
                    DiscoverySubmissionRules.IsReviewable(submission)));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failure getting discovery submission '{SubmissionId}'.", submissionId);
            return new(DiscoverySubmissionQueryStatus.Failed);
        }
    }

    public async Task<DiscoverySubmissionCommandResult> SaveReview(Guid submissionId,
        DiscoverySubmissionReviewRequest request, SupervisionCaller caller, CancellationToken c)
    {
        var (submission, refusal) = await LoadReviewable(submissionId, request.ETag, caller, c);
        if (refusal != null)
        {
            return refusal;
        }

        var reports = await discoveryResultsService.GetDocuments(submission!.DiscoveryResultsDocumentIds);
        var knownResultIds = reports.SelectMany(x => x.DiscoveryResults).Select(x => x.Id).ToHashSet();

        var invalid = (request.AcceptedResultIds ?? [])
            .Concat(request.ItemComments?.Select(x => x.ResultId) ?? [])
            .Where(id => !knownResultIds.Contains(id))
            .Distinct()
            .ToArray();
        if (invalid.Length > 0)
        {
            return new(DiscoverySubmissionCommandStatus.Invalid,
                "Result ids are not in this submission's reports.", InvalidIds: invalid);
        }

        if (TooLong(request.ReportComment) || (request.ItemComments?.Any(x => TooLong(x.Comment)) ?? false))
        {
            return new(DiscoverySubmissionCommandStatus.Invalid, $"Comments are limited to {MaxCommentLength} characters.");
        }

        if (request.ReportComment != null)
        {
            submission.ReportComment = string.IsNullOrWhiteSpace(request.ReportComment) ? null : request.ReportComment.Trim();
        }

        if (request.ItemComments != null)
        {
            var comments = request.ItemComments
                .Where(x => !string.IsNullOrWhiteSpace(x.Comment))
                .GroupBy(x => x.ResultId)
                .Select(g => new DiscoverySubmissionItemComment { ResultId = g.Key, Comment = g.Last().Comment.Trim() })
                .ToArray();
            submission.ItemComments = comments.Length > 0 ? comments : null;
        }

        if (request.AcceptedResultIds != null)
        {
            SetFinalSet(submission, request.AcceptedResultIds);
        }

        submission.SupervisorSubject = caller.Subject;
        AppendHistory(submission, caller.Subject, ReviewSavedAction);

        var etag = await discoverySubmissionsRepository.TryReplace(submission, request.ETag, c);
        if (etag == null)
        {
            return new(DiscoverySubmissionCommandStatus.Conflict, "Submission changed; reload and retry.");
        }

        return new(DiscoverySubmissionCommandStatus.Ok, ETag: etag, SubmissionStatus: submission.Status,
            Diff: CurrentDiff(submission));
    }

    public const string SubjectSuggestionRemovedAction = "SubjectSuggestionRemoved";
    private const int MaxRemoveSuggestionAttempts = 3;

    public async Task<DiscoverySubmissionCommandResult> RemoveSubjectSuggestion(Guid submissionId, Guid suggestionId,
        SupervisionCaller caller, CancellationToken c)
    {
        // No etag from the client: removal is idempotent and independent of other edits, so it re-reads on a 412.
        for (var attempt = 1; attempt <= MaxRemoveSuggestionAttempts; attempt++)
        {
            var submission = await discoverySubmissionsRepository.GetById(submissionId, c);
            if (submission == null)
            {
                return new(DiscoverySubmissionCommandStatus.NotFound);
            }

            if (!DiscoverySubmissionRules.CanReview(caller, submission))
            {
                return new(DiscoverySubmissionCommandStatus.Forbidden);
            }

            if (!DiscoverySubmissionRules.IsReviewable(submission))
            {
                return new(DiscoverySubmissionCommandStatus.Conflict, $"Submission is {submission.Status}.");
            }

            if (submission.SubjectSuggestions?.Any(x => x.Id == suggestionId) != true)
            {
                return new(DiscoverySubmissionCommandStatus.Ok, ETag: submission.ETag,
                    SubmissionStatus: submission.Status);
            }

            var remaining = submission.SubjectSuggestions.Where(x => x.Id != suggestionId).ToArray();
            submission.SubjectSuggestions = remaining.Length > 0 ? remaining : null;
            AppendHistory(submission, caller.Subject, SubjectSuggestionRemovedAction);
            var etag = await discoverySubmissionsRepository.TryReplace(submission, submission.ETag ?? "", c);
            if (etag != null)
            {
                return new(DiscoverySubmissionCommandStatus.Ok, ETag: etag, SubmissionStatus: submission.Status);
            }
        }

        return new(DiscoverySubmissionCommandStatus.Conflict, "Submission changed; retry.");
    }

    public async Task<DiscoverySubmissionCommandResult> Apply(Guid submissionId,
        DiscoverySubmissionApplyRequest request, SupervisionCaller caller, CancellationToken c)
    {
        var existing = await discoverySubmissionsRepository.GetById(submissionId, c);
        if (existing is { Status: DiscoverySubmissionStatus.Applied } &&
            DiscoverySubmissionRules.CanReview(caller, existing))
        {
            // Idempotent: a repeated apply is a no-op that reports the earlier outcome.
            return new(DiscoverySubmissionCommandStatus.Ok, "Already applied.", existing.ETag,
                existing.Status, CurrentDiff(existing));
        }

        var (submission, refusal) = await LoadReviewable(submissionId, request.ETag, caller, c, existing);
        if (refusal != null)
        {
            return refusal;
        }

        var reports = await discoveryResultsService.GetDocuments(submission!.DiscoveryResultsDocumentIds);
        var notHeld = submission.DiscoveryResultsDocumentIds
            .Where(id => reports.All(r => r.Id != id || r.State != DiscoveryResultsDocumentState.PendingSupervisor))
            .ToArray();
        if (notHeld.Length > 0)
        {
            logger.LogWarning("Apply of submission '{SubmissionId}' refused; reports no longer held: {DocumentIds}.",
                submissionId, string.Join(",", notHeld));
            return new(DiscoverySubmissionCommandStatus.Conflict,
                "One or more reports are no longer held for this submission.", InvalidIds: notHeld);
        }

        var knownResultIds = reports.SelectMany(x => x.DiscoveryResults).Select(x => x.Id).ToHashSet();
        var finalSet = (request.AcceptedResultIds ?? submission.SupervisorAcceptedResultIds ??
                        submission.SubmitterAcceptedResultIds).Distinct().ToArray();
        var invalid = finalSet.Where(id => !knownResultIds.Contains(id)).ToArray();
        if (invalid.Length > 0)
        {
            return new(DiscoverySubmissionCommandStatus.Invalid,
                "Result ids are not in this submission's reports.", InvalidIds: invalid);
        }

        // Claim with the caller's ETag AND persist Applying, so nothing else (apply, review, release, retry)
        // can act on the submission while ingestion runs.
        SetFinalSet(submission, finalSet);
        submission.SupervisorSubject = caller.Subject;
        submission.ApplyError = null;
        var previousStatus = submission.Status;
        BeginInProgress(submission, DiscoverySubmissionOperation.Apply, caller.Subject, finalSet);
        AppendHistory(submission, caller.Subject, ApplyStartedAction);
        var claimedETag = await discoverySubmissionsRepository.TryReplace(submission, request.ETag, c);
        if (claimedETag == null)
        {
            return new(DiscoverySubmissionCommandStatus.Conflict, "Submission changed; reload and retry.");
        }

        var historyAtClaim = submission.History.Length;
        // Claimed: from here the client cannot cancel the preflight answer, the enqueue or the terminal write
        // (submission 4a7d8838).
        var terminal = AfterClaim;
        var submitRequest = new DiscoverySubmitRequest
        {
            DiscoveryResultsDocumentIds = submission.DiscoveryResultsDocumentIds,
            ResultIds = finalSet,
            StagingSubmitter = StagingSubmitterFor(submission),
            LanguageDecisions = request.LanguageDecisions,
            IdentityDecisions = request.IdentityDecisions,
            SelectedIdentityKeys = request.SelectedIdentityKeys,
            KindDecisions = request.KindDecisions,
            SelectedKindKeys = request.SelectedKindKeys
        };

        // Language / kind / identity prompts stay on the request: they are short and interactive. Anything they
        // decide (a hold, every item cancelled, a failed probe) is answered now; otherwise the ingest is queued.
        var preflight = await discoveryCurationSubmitService.PreflightAsync(submitRequest, terminal);
        if (preflight != null)
        {
            return await CompleteApply(submission, claimedETag, historyAtClaim, finalSet, previousStatus, caller,
                preflight, terminal);
        }

        return await Enqueue(submission, claimedETag, historyAtClaim, DiscoverySubmissionOperation.Apply,
            previousStatus, caller, submitRequest, terminal);
    }

    /// <summary>
    /// Records an apply's result: a decision hold or a report conflict restores <paramref name="previousStatus"/>;
    /// otherwise the item outcomes and Applied / PartiallyApplied / ApplyFailed.
    /// </summary>
    /// <summary>
    /// Who a staged document from this submission is attributed to when <c>submitStaging</c> is on (S9, #1686): the
    /// supervised curator who submitted, with the supervisors captured on the hold, so the staged item is theirs and a
    /// supervisor reviews it as for any supervised submit.
    /// </summary>
    private static StagedSubmissionSubmitter StagingSubmitterFor(DiscoverySubmission submission) => new()
    {
        Subject = submission.SubmitterSubject,
        DisplayName = submission.SubmitterDisplayName,
        Permission = "curate:supervised",
        Supervised = true,
        SupervisorSubjects = submission.SupervisorSubjects
    };

    private async Task<DiscoverySubmissionCommandResult> CompleteApply(DiscoverySubmission submission,
        string claimedETag, int historyAtClaim, Guid[] finalSet, DiscoverySubmissionStatus previousStatus,
        SupervisionCaller caller, DiscoveryCurationSubmitResult result, CancellationToken terminal)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (result.Status == DiscoveryCurationSubmitStatus.LanguageDecisionRequired)
        {
            submission.Status = previousStatus;
            EndInProgress(submission);
            AppendHistory(submission, caller.Subject, "LanguageDecisionRequired");
            return await PersistApplyHold(submission, claimedETag, historyAtClaim,
                new(DiscoverySubmissionCommandStatus.LanguageDecisionRequired,
                    "A language decision is required before anything is created.",
                    Outcome: result.Outcome), terminal);
        }

        if (result.Status == DiscoveryCurationSubmitStatus.KindDecisionRequired)
        {
            submission.Status = previousStatus;
            EndInProgress(submission);
            AppendHistory(submission, caller.Subject, "KindDecisionRequired");
            return await PersistApplyHold(submission, claimedETag, historyAtClaim,
                new(DiscoverySubmissionCommandStatus.KindDecisionRequired,
                    "A kind decision is required before anything is created.",
                    Outcome: result.Outcome), terminal);
        }

        if (result.Status == DiscoveryCurationSubmitStatus.InvalidKindDecision)
        {
            submission.Status = previousStatus;
            EndInProgress(submission);
            AppendHistory(submission, caller.Subject, "InvalidKindDecision");
            return await PersistApplyHold(submission, claimedETag, historyAtClaim,
                new(DiscoverySubmissionCommandStatus.Invalid,
                    "select requires a recognised selectedKindKeys entry; the item was not created as a podcast.",
                    Outcome: result.Outcome), terminal);
        }

        if (result.Status == DiscoveryCurationSubmitStatus.KindTargetConflict)
        {
            submission.Status = previousStatus;
            EndInProgress(submission);
            AppendHistory(submission, caller.Subject, "KindTargetConflict");
            return await PersistApplyHold(submission, claimedETag, historyAtClaim,
                new(DiscoverySubmissionCommandStatus.Conflict,
                    FilmLinkConflictMessage,
                    Outcome: result.Outcome), terminal);
        }

        if (result.Status == DiscoveryCurationSubmitStatus.IdentityDecisionRequired)
        {
            submission.Status = previousStatus;
            EndInProgress(submission);
            AppendHistory(submission, caller.Subject, "IdentityDecisionRequired");
            return await PersistApplyHold(submission, claimedETag, historyAtClaim,
                new(DiscoverySubmissionCommandStatus.IdentityDecisionRequired,
                    "An identity decision is required before anything is created.",
                    Outcome: result.Outcome), terminal);
        }

        if (result.Status == DiscoveryCurationSubmitStatus.Conflict)
        {
            // The guarded PendingSupervisor -> Processed claim failed before any ingest; nothing happened.
            submission.Status = previousStatus;
            EndInProgress(submission);
            AppendHistory(submission, caller.Subject, ApplyConflictAction);
            return await PersistApplyHold(submission, claimedETag, historyAtClaim,
                new(DiscoverySubmissionCommandStatus.Conflict,
                    "One or more reports are no longer held for this submission.",
                    InvalidIds: result.UnavailableDocumentIds), terminal);
        }

        if (result.Outcome != null)
        {
            // Ingestion was attempted: from here the submission (not report state) tracks what is left to do.
            MergeOutcomes(submission, finalSet, result.Outcome, now,
                aborted: result.Status != DiscoveryCurationSubmitStatus.Ok);
            submission.AppliedAt = now;
            submission.Status = DiscoverySubmissionRules.DeriveStatus(submission.ItemOutcomes!);
            submission.ApplyError = submission.Status == DiscoverySubmissionStatus.Applied
                ? null
                : "One or more results failed to ingest; retry or abandon them.";
            AppendHistory(submission, caller.Subject, HistoryActionFor(submission.Status));
        }
        else
        {
            submission.Status = DiscoverySubmissionStatus.ApplyFailed;
            submission.ApplyError =
                "Apply failed before any result was submitted; reports were returned to PendingSupervisor.";
            AppendHistory(submission, caller.Subject, ApplyFailedAction);
        }

        EndInProgress(submission);
        return await Finish(submission, claimedETag, historyAtClaim, DiscoverySubmissionOperation.Apply, caller,
            result.Outcome, terminal);
    }

    public async Task<DiscoverySubmissionCommandResult> Retry(Guid submissionId,
        DiscoverySubmissionRetryRequest request, SupervisionCaller caller, CancellationToken c)
    {
        var submission = await discoverySubmissionsRepository.GetById(submissionId, c);
        if (submission == null)
        {
            return new(DiscoverySubmissionCommandStatus.NotFound);
        }

        if (!DiscoverySubmissionRules.CanReview(caller, submission))
        {
            return new(DiscoverySubmissionCommandStatus.Forbidden);
        }

        if (!DiscoverySubmissionRules.IsRetryable(submission))
        {
            return new(DiscoverySubmissionCommandStatus.Conflict,
                $"Submission is {submission.Status} with no failed items to retry.");
        }

        if (string.IsNullOrWhiteSpace(request.ETag) || request.ETag != submission.ETag)
        {
            return new(DiscoverySubmissionCommandStatus.Conflict, "Submission changed; reload and retry.");
        }

        var failed = submission.ItemOutcomes!
            .Where(x => x.State == DiscoverySubmissionItemState.Failed)
            .Select(x => x.ResultId)
            .ToHashSet();
        var abandon = (request.AbandonResultIds ?? []).Distinct().ToArray();
        var notFailed = abandon.Where(id => !failed.Contains(id)).ToArray();
        if (notFailed.Length > 0)
        {
            return new(DiscoverySubmissionCommandStatus.Invalid, "Only failed items can be abandoned.",
                InvalidIds: notFailed);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        foreach (var item in submission.ItemOutcomes!.Where(x => abandon.Contains(x.ResultId)))
        {
            item.State = DiscoverySubmissionItemState.Abandoned;
        }

        if (abandon.Length > 0)
        {
            AppendHistory(submission, caller.Subject, ItemsAbandonedAction);
        }

        // Only items still Failed are resubmitted; Succeeded and Abandoned items are never re-ingested.
        var toRetry = failed.Except(abandon).ToArray();
        submission.SupervisorSubject = caller.Subject;
        if (toRetry.Length == 0)
        {
            CloseOut(submission, caller.Subject);
            return await Finish(submission, request.ETag, submission.History.Length, null, caller, null, c);
        }

        // Persist Applying (operation Retry) in the claim so a concurrent retry fails IsRetryable (409).
        BeginInProgress(submission, DiscoverySubmissionOperation.Retry, caller.Subject, toRetry);
        AppendHistory(submission, caller.Subject, RetryStartedAction);
        var claimedETag = await discoverySubmissionsRepository.TryReplace(submission, request.ETag, c);
        if (claimedETag == null)
        {
            return new(DiscoverySubmissionCommandStatus.Conflict, "Submission changed; reload and retry.");
        }

        var historyAtClaim = submission.History.Length;
        var terminal = AfterClaim;
        var submitRequest = new DiscoverySubmitRequest
        {
            DiscoveryResultsDocumentIds = submission.DiscoveryResultsDocumentIds,
            ResultIds = toRetry,
            StagingSubmitter = StagingSubmitterFor(submission),
            LanguageDecisions = request.LanguageDecisions,
            IdentityDecisions = request.IdentityDecisions,
            SelectedIdentityKeys = request.SelectedIdentityKeys,
            KindDecisions = request.KindDecisions,
            SelectedKindKeys = request.SelectedKindKeys
        };

        var preflight = await discoveryCurationSubmitService.PreflightAsync(submitRequest, terminal);
        if (preflight != null)
        {
            return await CompleteRetry(submission, claimedETag, historyAtClaim, toRetry, caller, preflight, terminal);
        }

        return await Enqueue(submission, claimedETag, historyAtClaim, DiscoverySubmissionOperation.Retry,
            submission.StatusBeforeInProgress ?? submission.Status, caller, submitRequest, terminal);
    }

    /// <summary>
    /// Records a retry's result: a decision hold restores the status before the claim; otherwise the retried items'
    /// outcomes (a refusal marks them with the reason) and the derived status.
    /// </summary>
    private async Task<DiscoverySubmissionCommandResult> CompleteRetry(DiscoverySubmission submission,
        string claimedETag, int historyAtClaim, Guid[] toRetry, SupervisionCaller caller,
        DiscoveryCurationSubmitResult result, CancellationToken terminal)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (result.Status == DiscoveryCurationSubmitStatus.LanguageDecisionRequired)
        {
            submission.Status = submission.StatusBeforeInProgress ?? submission.Status;
            EndInProgress(submission);
            AppendHistory(submission, caller.Subject, "LanguageDecisionRequired");
            return RetryHold(
                await Finish(submission, claimedETag, historyAtClaim, DiscoverySubmissionOperation.Retry, caller,
                    result.Outcome, terminal),
                DiscoverySubmissionCommandStatus.LanguageDecisionRequired,
                "A language decision is required before anything is created.");
        }

        if (result.Status == DiscoveryCurationSubmitStatus.KindDecisionRequired)
        {
            submission.Status = submission.StatusBeforeInProgress ?? submission.Status;
            EndInProgress(submission);
            AppendHistory(submission, caller.Subject, "KindDecisionRequired");
            return RetryHold(
                await Finish(submission, claimedETag, historyAtClaim, DiscoverySubmissionOperation.Retry, caller,
                    result.Outcome, terminal),
                DiscoverySubmissionCommandStatus.KindDecisionRequired,
                "A kind decision is required before anything is created.");
        }

        if (result.Status == DiscoveryCurationSubmitStatus.InvalidKindDecision)
        {
            submission.Status = submission.StatusBeforeInProgress ?? submission.Status;
            EndInProgress(submission);
            AppendHistory(submission, caller.Subject, "InvalidKindDecision");
            return RetryHold(
                await Finish(submission, claimedETag, historyAtClaim, DiscoverySubmissionOperation.Retry, caller,
                    result.Outcome, terminal),
                DiscoverySubmissionCommandStatus.Invalid,
                "select requires a recognised selectedKindKeys entry; the item was not created as a podcast.");
        }

        if (result.Status == DiscoveryCurationSubmitStatus.KindTargetConflict)
        {
            submission.Status = submission.StatusBeforeInProgress ?? submission.Status;
            EndInProgress(submission);
            AppendHistory(submission, caller.Subject, "KindTargetConflict");
            return RetryHold(
                await Finish(submission, claimedETag, historyAtClaim, DiscoverySubmissionOperation.Retry, caller,
                    result.Outcome, terminal),
                DiscoverySubmissionCommandStatus.Conflict,
                FilmLinkConflictMessage);
        }

        if (result.Status == DiscoveryCurationSubmitStatus.IdentityDecisionRequired)
        {
            submission.Status = submission.StatusBeforeInProgress ?? submission.Status;
            EndInProgress(submission);
            AppendHistory(submission, caller.Subject, "IdentityDecisionRequired");
            return RetryHold(
                await Finish(submission, claimedETag, historyAtClaim, DiscoverySubmissionOperation.Retry, caller,
                    result.Outcome, terminal),
                DiscoverySubmissionCommandStatus.IdentityDecisionRequired,
                "An identity decision is required before anything is created.");
        }

        if (result.Outcome != null)
        {
            MergeOutcomes(submission, toRetry, result.Outcome, now,
                aborted: result.Status != DiscoveryCurationSubmitStatus.Ok);
        }
        else
        {
            foreach (var item in submission.ItemOutcomes!.Where(x => toRetry.Contains(x.ResultId)))
            {
                item.Error = result.Status == DiscoveryCurationSubmitStatus.Conflict
                    ? "Retry refused: a report is not Processed."
                    : "Retry failed before this result was submitted.";
                item.LastAttemptAt = now;
            }
        }

        EndInProgress(submission);
        CloseOut(submission, caller.Subject);
        return await Finish(submission, claimedETag, historyAtClaim, DiscoverySubmissionOperation.Retry, caller,
            result.Outcome, terminal);
    }

    /// <summary>
    /// Queues the ingest of a claimed, preflighted apply / retry and answers 202. If the message cannot be sent,
    /// nothing has been claimed beyond the submission itself, so the status before the claim is restored.
    /// </summary>
    private async Task<DiscoverySubmissionCommandResult> Enqueue(DiscoverySubmission submission, string claimedETag,
        int historyAtClaim, DiscoverySubmissionOperation operation, DiscoverySubmissionStatus previousStatus,
        SupervisionCaller caller, DiscoverySubmitRequest submitRequest, CancellationToken terminal)
    {
        var message = new DiscoverySubmissionApplyQueueMessage
        {
            SubmissionId = submission.Id,
            Operation = operation,
            InProgressSince = submission.InProgressSince!.Value,
            EnqueuedUtc = timeProvider.GetUtcNow().UtcDateTime,
            LanguageDecisions = submitRequest.LanguageDecisions,
            IdentityDecisions = submitRequest.IdentityDecisions,
            SelectedIdentityKeys = submitRequest.SelectedIdentityKeys,
            KindDecisions = submitRequest.KindDecisions,
            SelectedKindKeys = submitRequest.SelectedKindKeys
        };
        try
        {
            await applyQueue.EnqueueAsync(message, terminal);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Submission '{SubmissionId}': {Operation} could not be queued; restoring {Status}.",
                submission.Id, operation, previousStatus);
            submission.Status = previousStatus;
            EndInProgress(submission);
            submission.ApplyError = QueueFailedMessage;
            AppendHistory(submission, caller.Subject, ApplyQueueFailedAction);
            RefreshCounts(submission);
            var etag = await Persist(submission, claimedETag, historyAtClaim, operation, terminal);
            return new(DiscoverySubmissionCommandStatus.ApplyFailed, etag == null ? OutcomeNotRecorded : QueueFailedMessage,
                etag, etag == null ? null : submission.Status, CurrentDiff(submission),
                ItemOutcomes: submission.ItemOutcomes);
        }

        logger.LogInformation("Supervisor '{Supervisor}' queued {Operation} of submission '{SubmissionId}' ({Count} results).",
            caller.Subject, operation, submission.Id, submitRequest.ResultIds.Length);
        return new(DiscoverySubmissionCommandStatus.Accepted, QueuedMessage, claimedETag,
            DiscoverySubmissionStatus.Applying, CurrentDiff(submission), ItemOutcomes: submission.ItemOutcomes);
    }

    public async Task<DiscoverySubmissionCommandResult> ProcessQueued(DiscoverySubmissionApplyQueueMessage message,
        CancellationToken c)
    {
        var submission = await discoverySubmissionsRepository.GetById(message.SubmissionId, c);
        if (!IsHeldBy(submission, message))
        {
            // Already finished (a redelivered message after the terminal write), or an admin set its state.
            logger.LogWarning("Queued {Operation} of submission '{SubmissionId}' skipped: {Reason}",
                message.Operation, message.SubmissionId, NotHeldByMessage);
            return new(DiscoverySubmissionCommandStatus.Conflict, NotHeldByMessage);
        }

        var caller = WorkerCaller(submission!);
        if (message.Operation == DiscoverySubmissionOperation.Convert)
        {
            // Safe to run again after a redelivery: a link already staged is found, not staged twice.
            return await CompleteConvert(submission!, caller);
        }

        if (submission!.InProgressWorkerStartedAt != null)
        {
            // Redelivered after an earlier run started. Only an apply whose reports were never claimed is known to have
            // created nothing, so only that runs again; otherwise stop with every unfinished item Failed (retryable).
            if (message.Operation != DiscoverySubmissionOperation.Apply || !await ReportsStillHeld(submission))
            {
                return await Interrupt(submission, message.Operation, caller,
                    $"The queued {Describe(message.Operation)} stopped part-way through and was not run again.");
            }

            logger.LogWarning(
                "Queued apply of submission '{SubmissionId}' was redelivered before its reports were claimed; running it again.",
                submission.Id);
        }

        submission.InProgressWorkerStartedAt = timeProvider.GetUtcNow().UtcDateTime;
        var etag = await discoverySubmissionsRepository.TryReplace(submission, submission.ETag!, c);
        if (etag == null)
        {
            logger.LogWarning("Queued {Operation} of submission '{SubmissionId}' skipped: the submission changed before it started.",
                message.Operation, submission.Id);
            return new(DiscoverySubmissionCommandStatus.Conflict, NotHeldByMessage);
        }

        var historyAtClaim = submission.History.Length;
        var resultIds = submission.InProgressResultIds ?? [];
        var terminal = AfterClaim;
        var request = new DiscoverySubmitRequest
        {
            DiscoveryResultsDocumentIds = submission.DiscoveryResultsDocumentIds,
            ResultIds = resultIds,
            StagingSubmitter = StagingSubmitterFor(submission),
            LanguageDecisions = message.LanguageDecisions,
            IdentityDecisions = message.IdentityDecisions,
            SelectedIdentityKeys = message.SelectedIdentityKeys,
            KindDecisions = message.KindDecisions,
            SelectedKindKeys = message.SelectedKindKeys
        };

        if (message.Operation == DiscoverySubmissionOperation.Apply)
        {
            var previousStatus = submission.StatusBeforeInProgress ?? DiscoverySubmissionStatus.Pending;
            var applied = await discoveryCurationSubmitService.ApplyHeldAsync(request, terminal);
            return await CompleteApply(submission, etag, historyAtClaim, resultIds, previousStatus, caller, applied,
                terminal);
        }

        var retried = await discoveryCurationSubmitService.RetryItemsAsync(request, terminal);
        return await CompleteRetry(submission, etag, historyAtClaim, resultIds, caller, retried, terminal);
    }

    public async Task<DiscoverySubmissionCommandResult> AbandonPoisoned(DiscoverySubmissionApplyQueueMessage message,
        CancellationToken c)
    {
        var submission = await discoverySubmissionsRepository.GetById(message.SubmissionId, c);
        if (!IsHeldBy(submission, message))
        {
            logger.LogWarning("Poisoned {Operation} of submission '{SubmissionId}' ignored: {Reason}",
                message.Operation, message.SubmissionId, NotHeldByMessage);
            return new(DiscoverySubmissionCommandStatus.Conflict, NotHeldByMessage);
        }

        logger.LogError("Queued {Operation} of submission '{SubmissionId}' failed repeatedly; ending the claim.",
            message.Operation, message.SubmissionId);
        if (message.Operation == DiscoverySubmissionOperation.Convert)
        {
            return await FailConvert(submission!, WorkerCaller(submission!), ConvertIncompleteMessage);
        }

        return await Interrupt(submission!, message.Operation, WorkerCaller(submission!),
            $"The queued {Describe(message.Operation)} failed repeatedly and was stopped.");
    }

    /// <summary>
    /// Ends a queued claim that cannot finish normally, so the submission is never stranded Applying. An apply whose
    /// reports are still held created nothing: ApplyFailed with no item outcomes, so it can be applied again.
    /// Otherwise every unfinished item is Failed with <paramref name="reason"/>, so the supervisor can Retry it.
    /// </summary>
    private async Task<DiscoverySubmissionCommandResult> Interrupt(DiscoverySubmission submission,
        DiscoverySubmissionOperation operation, SupervisionCaller caller, string reason)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var historyAt = submission.History.Length;
        if (operation == DiscoverySubmissionOperation.Apply && submission.ItemOutcomes == null &&
            await ReportsStillHeld(submission))
        {
            submission.Status = DiscoverySubmissionStatus.ApplyFailed;
            submission.ApplyError = $"{reason} Nothing was created; apply again.";
            AppendHistory(submission, caller.Subject, ApplyInterruptedAction);
        }
        else
        {
            var byId = (submission.ItemOutcomes ?? []).ToDictionary(x => x.ResultId);
            foreach (var id in submission.InProgressResultIds ?? [])
            {
                if (!byId.TryGetValue(id, out var item))
                {
                    item = new DiscoverySubmissionItemOutcome { ResultId = id };
                    byId[id] = item;
                }

                if (item.State == DiscoverySubmissionItemState.Succeeded)
                {
                    continue;
                }

                item.State = DiscoverySubmissionItemState.Failed;
                item.Error = $"{reason} Retry submits it again; anything already created is reported as existing.";
                item.LastAttemptAt = now;
            }

            submission.ItemOutcomes = byId.Values.ToArray();
            if (operation == DiscoverySubmissionOperation.Apply)
            {
                submission.AppliedAt ??= now;
            }

            AppendHistory(submission, caller.Subject, ApplyInterruptedAction);
            CloseOut(submission, caller.Subject);
        }

        EndInProgress(submission);
        return await Finish(submission, submission.ETag!, historyAt, operation, caller, null, AfterClaim);
    }

    private static bool IsHeldBy(DiscoverySubmission? submission, DiscoverySubmissionApplyQueueMessage message) =>
        submission is { Status: DiscoverySubmissionStatus.Applying, InProgressSince: { } since } &&
        submission.InProgressOperation == message.Operation &&
        Math.Abs((since - message.InProgressSince).TotalMilliseconds) < 1;

    private async Task<bool> ReportsStillHeld(DiscoverySubmission submission)
    {
        var reports = await discoveryResultsService.GetDocuments(submission.DiscoveryResultsDocumentIds);
        return submission.DiscoveryResultsDocumentIds.All(id =>
            reports.Any(r => r.Id == id && r.State == DiscoveryResultsDocumentState.PendingSupervisor));
    }

    /// <summary>The supervisor who claimed the submission; the worker acts (and writes history) on their behalf.</summary>
    private static SupervisionCaller WorkerCaller(DiscoverySubmission submission) =>
        new(submission.InProgressBy ?? submission.SupervisorSubject ?? "discovery-apply-queue", false, true);

    private static string Describe(DiscoverySubmissionOperation operation) =>
        operation == DiscoverySubmissionOperation.Retry ? "retry" : "apply";

    public async Task<DiscoverySubmissionConversionResult> ConvertHeldToStaged(SupervisionCaller caller,
        CancellationToken c)
    {
        if (!submitStagingOptions.Value.Enabled)
        {
            return new(DiscoverySubmissionCommandStatus.NotFound);
        }

        if (!caller.IsAdmin)
        {
            return new(DiscoverySubmissionCommandStatus.Forbidden);
        }

        var held = new List<DiscoverySubmission>();
        var needsAttention = 0;
        foreach (var status in new[]
                 {
                     DiscoverySubmissionStatus.Pending, DiscoverySubmissionStatus.ApplyFailed,
                     DiscoverySubmissionStatus.PartiallyApplied, DiscoverySubmissionStatus.Applying
                 })
        {
            await foreach (var submission in discoverySubmissionsRepository.GetByStatus(status, c))
            {
                if (DiscoverySubmissionRules.IsReviewable(submission))
                {
                    held.Add(submission);
                }
                else
                {
                    needsAttention++;
                }
            }
        }

        var queued = 0;
        var notQueued = 0;
        foreach (var submission in held)
        {
            var picks = submission.SupervisorAcceptedResultIds ?? submission.SubmitterAcceptedResultIds;
            var previousStatus = submission.Status;
            submission.ApplyError = null;
            BeginInProgress(submission, DiscoverySubmissionOperation.Convert, caller.Subject, picks);
            AppendHistory(submission, caller.Subject, ConvertStartedAction);
            var claimedETag = submission.ETag == null
                ? null
                : await discoverySubmissionsRepository.TryReplace(submission, submission.ETag, c);
            if (claimedETag == null)
            {
                notQueued++;
                continue;
            }

            var result = await Enqueue(submission, claimedETag, submission.History.Length,
                DiscoverySubmissionOperation.Convert, previousStatus, caller,
                new DiscoverySubmitRequest
                {
                    DiscoveryResultsDocumentIds = submission.DiscoveryResultsDocumentIds,
                    ResultIds = picks
                }, AfterClaim);
            if (result.Status == DiscoverySubmissionCommandStatus.Accepted)
            {
                queued++;
            }
            else
            {
                notQueued++;
            }
        }

        return new(DiscoverySubmissionCommandStatus.Accepted, queued, notQueued, needsAttention);
    }

    /// <summary>
    /// Stages a held submission's picks and retires it: its reports leave supervisor review, picked cards are staged
    /// for the submitter's supervisors to create, and the other cards are open again.
    /// </summary>
    private async Task<DiscoverySubmissionCommandResult> CompleteConvert(DiscoverySubmission submission,
        SupervisionCaller caller)
    {
        if (!submitStagingOptions.Value.Enabled)
        {
            return await FailConvert(submission, caller, ConvertDisabledMessage);
        }

        var terminal = AfterClaim;
        bool converted;
        try
        {
            converted = await discoveryCurationSubmitService.StageHeldAsync(
                submission.DiscoveryResultsDocumentIds, submission.InProgressResultIds ?? [],
                StagingSubmitterFor(submission), NotesFor(submission), terminal);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Staged conversion failed for submission '{SubmissionId}'.", submission.Id);
            converted = false;
        }

        if (!converted)
        {
            return await FailConvert(submission, caller, ConvertIncompleteMessage);
        }

        var historyAt = submission.History.Length;
        submission.Status = DiscoverySubmissionStatus.Released;
        submission.ReleasedAt = timeProvider.GetUtcNow().UtcDateTime;
        submission.ReleaseReason = ConvertedReason;
        submission.SupervisorSubject = caller.Subject;
        EndInProgress(submission);
        AppendHistory(submission, caller.Subject, ConvertedAction);
        var etag = await Persist(submission, submission.ETag!, historyAt, DiscoverySubmissionOperation.Convert, terminal);
        await discoveryResultsService.UpdateDiscoveryInfoContent();
        return etag == null
            ? new(DiscoverySubmissionCommandStatus.ApplyFailed, OutcomeNotRecorded)
            : new(DiscoverySubmissionCommandStatus.Ok, ConvertedReason, etag, submission.Status);
    }

    private async Task<DiscoverySubmissionCommandResult> FailConvert(DiscoverySubmission submission,
        SupervisionCaller caller, string reason)
    {
        var historyAt = submission.History.Length;
        submission.Status = submission.StatusBeforeInProgress ?? DiscoverySubmissionStatus.Pending;
        submission.ApplyError = reason;
        EndInProgress(submission);
        AppendHistory(submission, caller.Subject, ConvertFailedAction);
        var etag = await Persist(submission, submission.ETag!, historyAt, DiscoverySubmissionOperation.Convert,
            AfterClaim);
        return new(DiscoverySubmissionCommandStatus.ApplyFailed, reason, etag,
            etag == null ? null : submission.Status);
    }

    private static IReadOnlyDictionary<Guid, StagedSubmitterNotes> NotesFor(DiscoverySubmission submission)
    {
        var notes = new Dictionary<Guid, StagedSubmitterNotes>();
        foreach (var id in (submission.InProgressResultIds ?? []).Distinct())
        {
            var item = new StagedSubmitterNotes
            {
                SubmissionNote = submission.SubmissionNote,
                Item = submission.SubmitterItems?.FirstOrDefault(x => x.ResultId == id),
                SubjectSuggestions = submission.SubjectSuggestions?.Where(x => x.ResultId == id).ToArray() is
                    { Length: > 0 } suggestions
                    ? suggestions
                    : null
            };
            if (item is not { SubmissionNote: null, Item: null, SubjectSuggestions: null })
            {
                notes[id] = item;
            }
        }

        return notes;
    }

    public async Task<DiscoverySubmissionCommandResult> Release(Guid submissionId,
        DiscoverySubmissionReleaseRequest request, SupervisionCaller caller, CancellationToken c)
    {
        if (TooLong(request.Reason))
        {
            return new(DiscoverySubmissionCommandStatus.Invalid, $"Reason is limited to {MaxCommentLength} characters.");
        }

        // Only a submission with nothing ingested (reports still held) can be released.
        var (submission, refusal) = await LoadReviewable(submissionId, request.ETag, caller, c);
        if (refusal != null)
        {
            return refusal;
        }

        BeginInProgress(submission!, DiscoverySubmissionOperation.Release, caller.Subject, null);
        AppendHistory(submission!, caller.Subject, ReleaseStartedAction);
        var claimedETag = await discoverySubmissionsRepository.TryReplace(submission!, request.ETag, c);
        if (claimedETag == null)
        {
            return new(DiscoverySubmissionCommandStatus.Conflict, "Submission changed; reload and retry.");
        }

        var historyAtClaim = submission!.History.Length;
        var terminal = AfterClaim;

        var notReleased = new List<Guid>();
        foreach (var documentId in submission!.DiscoveryResultsDocumentIds)
        {
            if (!await discoveryResultsRepository.TryTransitionState(documentId,
                    DiscoveryResultsDocumentState.PendingSupervisor, DiscoveryResultsDocumentState.Unprocessed, terminal))
            {
                notReleased.Add(documentId);
            }
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        submission.Status = DiscoverySubmissionStatus.Released;
        submission.ReleasedAt = now;
        submission.ReleaseReason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        submission.SupervisorSubject = caller.Subject;
        EndInProgress(submission);
        AppendHistory(submission, caller.Subject, ReleasedAction);
        var finalETag = await Persist(submission, claimedETag, historyAtClaim, DiscoverySubmissionOperation.Release, terminal);
        await discoveryResultsService.UpdateDiscoveryInfoContent();
        if (finalETag == null)
        {
            return new(DiscoverySubmissionCommandStatus.ApplyFailed, OutcomeNotRecorded, null,
                DiscoverySubmissionStatus.Applying);
        }

        if (notReleased.Count > 0)
        {
            logger.LogWarning("Released submission '{SubmissionId}' but reports were not held: {DocumentIds}.",
                submissionId, string.Join(",", notReleased));
        }

        return new(DiscoverySubmissionCommandStatus.Ok,
            notReleased.Count > 0 ? "Some reports were not held and were left unchanged." : null,
            finalETag, submission.Status, InvalidIds: notReleased.Count > 0 ? notReleased : null);
    }

    public async Task<DiscoverySubmissionCommandResult> ReleaseStuckReport(Guid documentId,
        DiscoveryReportReleaseRequest request, SupervisionCaller caller, CancellationToken c)
    {
        if (!caller.IsAdmin)
        {
            return new(DiscoverySubmissionCommandStatus.Forbidden);
        }

        var report = await discoveryResultsRepository.GetById(documentId);
        if (report == null)
        {
            return new(DiscoverySubmissionCommandStatus.NotFound);
        }

        if (report.State != DiscoveryResultsDocumentState.PendingSupervisor)
        {
            return new(DiscoverySubmissionCommandStatus.Conflict, $"Report is {report.State}, not PendingSupervisor.");
        }

        var live = (await discoverySubmissionsRepository.GetByStatus(DiscoverySubmissionStatus.Pending, c).ToListAsync(c))
            .Concat(await discoverySubmissionsRepository.GetByStatus(DiscoverySubmissionStatus.ApplyFailed, c)
                .ToListAsync(c))
            .Concat(await discoverySubmissionsRepository.GetByStatus(DiscoverySubmissionStatus.Applying, c)
                .ToListAsync(c))
            .Where(x => (DiscoverySubmissionRules.IsReviewable(x) || x.Status == DiscoverySubmissionStatus.Applying) &&
                        x.DiscoveryResultsDocumentIds.Contains(documentId))
            .Select(x => x.Id)
            .ToArray();
        if (live.Length > 0)
        {
            return new(DiscoverySubmissionCommandStatus.Conflict,
                "Report is held by a live submission; release that submission instead.", InvalidIds: live);
        }

        if (!await discoveryResultsRepository.TryTransitionState(documentId,
                DiscoveryResultsDocumentState.PendingSupervisor, DiscoveryResultsDocumentState.Unprocessed, c))
        {
            return new(DiscoverySubmissionCommandStatus.Conflict, "Report changed concurrently.");
        }

        logger.LogWarning("Admin '{Admin}' released stuck report '{DocumentId}' to Unprocessed. Reason: {Reason}.",
            caller.Subject, documentId, request.Reason);
        await discoveryResultsService.UpdateDiscoveryInfoContent();
        return new(DiscoverySubmissionCommandStatus.Ok, "Report released to Unprocessed.");
    }

    public async Task<DiscoverySubmissionCommandResult> SetState(Guid submissionId,
        DiscoverySubmissionSetStateRequest request, SupervisionCaller caller, CancellationToken c)
    {
        if (!caller.IsAdmin)
        {
            return new(DiscoverySubmissionCommandStatus.Forbidden);
        }

        // Names only: Enum.TryParse would also accept numeric strings. Applying is refused: in-progress fields are
        // cleared here, so an Applying submission with no running operation would be stuck.
        var to = Enum.GetValues<DiscoverySubmissionStatus>()
            .Where(x => x is not (DiscoverySubmissionStatus.None or DiscoverySubmissionStatus.Applying))
            .Select(x => (DiscoverySubmissionStatus?)x)
            .FirstOrDefault(x => string.Equals(x.ToString(), request.Status?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (to == null)
        {
            return new(DiscoverySubmissionCommandStatus.Invalid, $"Unknown status '{request.Status}'.");
        }

        if (TooLong(request.Reason))
        {
            return new(DiscoverySubmissionCommandStatus.Invalid, $"Reason exceeds {MaxCommentLength} characters.");
        }

        var submission = await discoverySubmissionsRepository.GetById(submissionId, c);
        if (submission == null)
        {
            return new(DiscoverySubmissionCommandStatus.NotFound);
        }

        if (string.IsNullOrWhiteSpace(request.ETag) || request.ETag != submission.ETag)
        {
            return new(DiscoverySubmissionCommandStatus.Conflict, "Submission changed; reload and retry.");
        }

        // Manual admin override: sets the status only. Report states and item outcomes are deliberately untouched.
        var from = submission.Status;
        submission.Status = to.Value;
        EndInProgress(submission);
        submission.History =
        [
            .. submission.History,
            new DiscoverySubmissionHistoryEntry
            {
                At = timeProvider.GetUtcNow().UtcDateTime,
                ActorSubject = caller.Subject,
                Action = StateChangedAction,
                FromStatus = from,
                ToStatus = to.Value,
                Reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason
            }
        ];
        var etag = await discoverySubmissionsRepository.TryReplace(submission, request.ETag, c);
        if (etag == null)
        {
            return new(DiscoverySubmissionCommandStatus.Conflict, "Submission changed; reload and retry.");
        }

        logger.LogWarning("Admin '{Admin}' set submission '{SubmissionId}' state {From} -> {To}.",
            caller.Subject, submissionId, from, to);
        return new(DiscoverySubmissionCommandStatus.Ok, ETag: etag, SubmissionStatus: to.Value,
            Diff: CurrentDiff(submission), ItemOutcomes: submission.ItemOutcomes);
    }

    private void CloseOut(DiscoverySubmission submission, string actor)
    {
        submission.Status = DiscoverySubmissionRules.DeriveStatus(submission.ItemOutcomes!);
        submission.ApplyError = submission.Status == DiscoverySubmissionStatus.Applied
            ? null
            : "One or more results failed to ingest; retry or abandon them.";
        RefreshCounts(submission);
        AppendHistory(submission, actor, HistoryActionFor(submission.Status));
    }

    /// <summary>
    /// A preflight hold restores the reviewable status but still changes the submission's etag twice.
    /// Return the final etag so the decision re-POST can claim that version, never the page's stale version.
    /// </summary>
    private async Task<DiscoverySubmissionCommandResult> PersistApplyHold(DiscoverySubmission submission,
        string claimedETag, int historyAtClaim, DiscoverySubmissionCommandResult result, CancellationToken c)
    {
        var finalETag = await Persist(submission, claimedETag, historyAtClaim, DiscoverySubmissionOperation.Apply, c);
        return finalETag == null
            ? new(DiscoverySubmissionCommandStatus.ApplyFailed, OutcomeNotRecorded)
            : result with { ETag = finalETag };
    }

    /// <summary>
    /// Labels a recorded retry hold with its decision status. An unrecorded restore (no etag) keeps Finish's
    /// ApplyFailed / OutcomeNotRecorded result, so the client never re-POSTs a decision with a stale etag.
    /// </summary>
    private static DiscoverySubmissionCommandResult RetryHold(DiscoverySubmissionCommandResult finished,
        DiscoverySubmissionCommandStatus status, string message) =>
        finished.ETag == null ? finished : finished with { Status = status, Message = message };

    private async Task<DiscoverySubmissionCommandResult> Finish(DiscoverySubmission submission, string etag,
        int historyAtClaim, DiscoverySubmissionOperation? operation, SupervisionCaller caller,
        DiscoverySubmitOutcome? outcome, CancellationToken c)
    {
        RefreshCounts(submission);
        var finalETag = await Persist(submission, etag, historyAtClaim, operation, c);
        if (finalETag == null)
        {
            return new(DiscoverySubmissionCommandStatus.ApplyFailed, OutcomeNotRecorded, null, null,
                CurrentDiff(submission), outcome, ItemOutcomes: submission.ItemOutcomes);
        }

        logger.LogInformation("Supervisor '{Supervisor}' acted on submission '{SubmissionId}': {Status}.",
            caller.Subject, submission.Id, submission.Status);

        return new(
            submission.Status == DiscoverySubmissionStatus.ApplyFailed
                ? DiscoverySubmissionCommandStatus.ApplyFailed
                : DiscoverySubmissionCommandStatus.Ok,
            submission.ApplyError, finalETag, submission.Status, CurrentDiff(submission), outcome,
            ItemOutcomes: submission.ItemOutcomes);
    }

    public const int MaxFinalWriteAttempts = 3;

    /// <summary>
    /// Token used once an operation has claimed the submission: the ingest and the terminal write (status, item
    /// outcomes, lock release) must complete even if the client or the Cloudflare proxy hangs up, otherwise the
    /// submission is stranded Applying with episodes already created (submission 4a7d8838, 13 Oct 2026).
    /// </summary>
    private static CancellationToken AfterClaim => CancellationToken.None;

    public const string OutcomeNotRecorded =
        "Outcome could not be recorded because the submission changed concurrently; reload it (if it stays Applying, an admin can set its status with POST DiscoverySubmissions/{id}/state).";

    /// <summary>
    /// Writes the operation's result. On a 412 it re-reads and, only while the stored submission is still held by
    /// <paramref name="operation"/> (or, with no operation, unchanged in status), re-applies our result onto it, keeping
    /// history entries others added since the claim. Bounded; returns <c>null</c> if it cannot be recorded.
    /// </summary>
    private async Task<string?> Persist(DiscoverySubmission submission, string etag, int historyAtClaim,
        DiscoverySubmissionOperation? operation, CancellationToken c)
    {
        var ours = submission.History.Skip(historyAtClaim).ToArray();
        var currentETag = etag;
        for (var attempt = 1; attempt <= MaxFinalWriteAttempts; attempt++)
        {
            var written = await discoverySubmissionsRepository.TryReplace(submission, currentETag, c);
            if (written != null)
            {
                return written;
            }

            var fresh = await discoverySubmissionsRepository.GetById(submission.Id, c);
            // Only merge onto a submission still held by this operation; anything else is a genuine conflict.
            var stillOurs = operation != null && fresh != null &&
                            fresh.Status == DiscoverySubmissionStatus.Applying && fresh.InProgressOperation == operation;
            if (!stillOurs || fresh!.ETag == null)
            {
                break;
            }

            submission.History = [.. fresh.History, .. ours.Where(o => !fresh.History.Any(h =>
                h.At == o.At && h.Action == o.Action && h.ActorSubject == o.ActorSubject))];
            currentETag = fresh.ETag;
            logger.LogWarning("Submission '{SubmissionId}' final write got 412 (attempt {Attempt}); merged and retrying.",
                submission.Id, attempt);
        }

        logger.LogError("Submission '{SubmissionId}': outcome {Status} could not be recorded.", submission.Id,
            submission.Status);
        return null;
    }

    private void BeginInProgress(DiscoverySubmission submission, DiscoverySubmissionOperation operation, string actor,
        Guid[]? resultIds)
    {
        submission.StatusBeforeInProgress = submission.Status;
        submission.Status = DiscoverySubmissionStatus.Applying;
        submission.InProgressOperation = operation;
        submission.InProgressSince = timeProvider.GetUtcNow().UtcDateTime;
        submission.InProgressBy = actor;
        submission.InProgressResultIds = resultIds;
    }

    private static void EndInProgress(DiscoverySubmission submission)
    {
        submission.InProgressOperation = null;
        submission.InProgressSince = null;
        submission.InProgressBy = null;
        submission.InProgressResultIds = null;
        submission.InProgressWorkerStartedAt = null;
        submission.StatusBeforeInProgress = null;
    }

    /// <summary>
    /// Records per-result outcomes for <paramref name="targetIds"/>. Results the ingest never reached are Failed
    /// with a reason, so they can be retried.
    /// </summary>
    private static void MergeOutcomes(DiscoverySubmission submission, IEnumerable<Guid> targetIds,
        DiscoverySubmitOutcome outcome, DateTime now, bool aborted)
    {
        var byId = (submission.ItemOutcomes ?? []).ToDictionary(x => x.ResultId);
        foreach (var id in targetIds)
        {
            if (!byId.TryGetValue(id, out var item))
            {
                item = new DiscoverySubmissionItemOutcome { ResultId = id };
                byId[id] = item;
            }

            var attempt = outcome.Results.LastOrDefault(x => x.DiscoveryItemId == id);
            item.LastAttemptAt = now;
            if (attempt == null)
            {
                item.State = DiscoverySubmissionItemState.Failed;
                item.Error = aborted
                    ? "Not attempted: the run stopped before this result was submitted."
                    : "Result not found in its report.";
                continue;
            }

            item.Attempts++;
            item.EpisodeId = attempt.EpisodeId;
            item.PodcastId = attempt.PodcastId;
            item.ContentKind = attempt.ContentKind;
            item.Message = attempt.Message;
            var failedAttempt = attempt.Message == DiscoverySubmitItemOutcomeMessages.Error;
            item.State = failedAttempt ? DiscoverySubmissionItemState.Failed : DiscoverySubmissionItemState.Succeeded;
            item.Error = failedAttempt ? attempt.Error ?? "Submit failed." : null;
        }

        submission.ItemOutcomes = byId.Values.ToArray();
    }

    private static void RefreshCounts(DiscoverySubmission submission)
    {
        if (submission.ItemOutcomes == null)
        {
            return;
        }

        submission.ErroredResultIds = submission.ItemOutcomes
            .Where(x => x.State == DiscoverySubmissionItemState.Failed).Select(x => x.ResultId).ToArray();
        submission.AppliedResultCount =
            submission.ItemOutcomes.Count(x => x.State == DiscoverySubmissionItemState.Succeeded);
    }

    private static string HistoryActionFor(DiscoverySubmissionStatus status) => status switch
    {
        DiscoverySubmissionStatus.Applied => AppliedAction,
        DiscoverySubmissionStatus.PartiallyApplied => PartiallyAppliedAction,
        _ => ApplyFailedAction
    };

    private async Task<(DiscoverySubmission? Submission, DiscoverySubmissionCommandResult? Refusal)> LoadReviewable(
        Guid submissionId, string etag, SupervisionCaller caller, CancellationToken c,
        DiscoverySubmission? alreadyLoaded = null)
    {
        var submission = alreadyLoaded ?? await discoverySubmissionsRepository.GetById(submissionId, c);
        if (submission == null)
        {
            return (null, new(DiscoverySubmissionCommandStatus.NotFound));
        }

        if (!DiscoverySubmissionRules.CanReview(caller, submission))
        {
            return (null, new(DiscoverySubmissionCommandStatus.Forbidden));
        }

        if (!DiscoverySubmissionRules.IsReviewable(submission))
        {
            return (null, new(DiscoverySubmissionCommandStatus.Conflict, $"Submission is {submission.Status}."));
        }

        if (string.IsNullOrWhiteSpace(etag) || etag != submission.ETag)
        {
            return (null, new(DiscoverySubmissionCommandStatus.Conflict, "Submission changed; reload and retry."));
        }

        return (submission, null);
    }

    private static void SetFinalSet(DiscoverySubmission submission, IEnumerable<Guid> finalSet)
    {
        var final = finalSet.Distinct().ToArray();
        var diff = DiscoverySubmissionRules.ComputeDiff(submission.SubmitterAcceptedResultIds, final);
        submission.SupervisorAcceptedResultIds = final;
        submission.AddedBySupervisorResultIds = diff.Added;
        submission.RemovedBySupervisorResultIds = diff.Removed;
    }

    private static DiscoverySubmissionDiff? CurrentDiff(DiscoverySubmission s) =>
        s.AddedBySupervisorResultIds == null || s.RemovedBySupervisorResultIds == null
            ? null
            : new DiscoverySubmissionDiff(s.AddedBySupervisorResultIds, s.RemovedBySupervisorResultIds);

    private void AppendHistory(DiscoverySubmission submission, string actor, string action) =>
        submission.History =
        [
            .. submission.History,
            new DiscoverySubmissionHistoryEntry { At = timeProvider.GetUtcNow().UtcDateTime, ActorSubject = actor, Action = action }
        ];

    private static bool TooLong(string? comment) => comment is { Length: > MaxCommentLength };
}
