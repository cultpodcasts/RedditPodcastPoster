using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;

namespace RedditPodcastPoster.UrlSubmission.Staging;

/// <summary>
/// "Add all high-confidence" (#1211 / S9, proposal §4/§12): commits every Staged Discovery item whose guess is High
/// confidence and whose preselected kind and parent need no curator decision. Medium and Low items, items with a
/// language or identity hold, and items whose parent is ambiguous stay staged. A supervised submitter's item is
/// committed only when it is a <c>supervisorCreates</c> pick (#2253) and the caller may create it. Each item commits on its own through
/// the idempotent S7 committer, so a failure on one never rolls back the others.
/// </summary>
public interface IStagedSubmissionBulkCommitter
{
    /// <param name="actorIsSupervisor">The caller holds <c>supervise</c> or <c>admin</c>.</param>
    Task<IReadOnlyList<StagedBulkCommitItem>> CommitHighConfidence(
        string actorSubject,
        bool actorIsSupervisor,
        bool actorIsAdmin,
        IndexingContext indexingContext,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Supervisor bulk approve (#1802, slice B of #1686): approves each named item awaiting supervisor review, in order,
    /// through the single-item <see cref="IStagedSubmissionCommitter.ApproveSupervisorReview"/>. At most
    /// <see cref="StagedSubmissionBulkCommitter.MaxPerCall"/> distinct items; one bad item never aborts the others.
    /// </summary>
    Task<IReadOnlyList<StagedBulkApproveItem>> ApproveSupervisorReviews(
        string approverSubject,
        bool approverIsAdmin,
        IReadOnlyList<StagedBulkApproveRequestItem> items,
        IndexingContext indexingContext,
        CancellationToken cancellationToken = default);
}

/// <summary>One item of a bulk approve: the staged id and the ETag (If-Match value) the supervisor saw for it.</summary>
public sealed record StagedBulkApproveRequestItem(Guid Id, string? ETag);

/// <summary>One item's approve result: the single-item committer outcome, carried through untouched (ids, per-URL outcomes).</summary>
public sealed record StagedBulkApproveItem(Guid StagedSubmissionId, StagedCommitOutcome Outcome)
{
    /// <summary>True only when the item is now committed; a refused, conflicting or failed item is not a success (#1749).</summary>
    public bool Succeeded => Outcome.Outcome is StagedCommitOutcomeKind.Committed
        or StagedCommitOutcomeKind.AlreadyCommitted;
}

/// <summary>One item's result: committed (with the committer outcome) or skipped with the reason it stays staged.</summary>
public sealed record StagedBulkCommitItem(
    Guid StagedSubmissionId,
    bool Attempted,
    StagedCommitOutcome? Outcome = null,
    string? SkippedReason = null)
{
    /// <summary>True only when the item is now committed; a refused or conflicting attempt is not a success.</summary>
    public bool Succeeded => Outcome?.Outcome is StagedCommitOutcomeKind.Committed
        or StagedCommitOutcomeKind.AlreadyCommitted;
}

public sealed class StagedSubmissionBulkCommitter(
    IStagedSubmissionService stagedSubmissionService,
    IStagedSubmissionCommitter stagedSubmissionCommitter,
    TimeProvider timeProvider,
    IOptions<SubmitStagingOptions> options,
    ILogger<StagedSubmissionBulkCommitter> logger) : IStagedSubmissionBulkCommitter
{
    /// <summary>
    /// The most items one call commits, to keep one call bounded. Only a commit that
    /// succeeds counts: a refused, conflicting or failed item stays Staged and is listed first on the next call, so
    /// counting it would let about <see cref="MaxPerCall"/> persistent refusals pin the window and starve every later
    /// item (#1753). The rest stay staged and are reported as left for the next call; calling again continues.
    /// </summary>
    public const int MaxPerCall = 50;

    /// <summary>
    /// The most commit attempts one call makes, successful or not. This is an unmeasured bound, not a derived one:
    /// <c>host.json</c> sets no <c>functionTimeout</c>, so the practical limit is the HTTP front end (about 230 s), and
    /// 150 attempts inside that is roughly 1.5 s each. A non-success attempt is not always cheap (a <c>Rejected</c> one
    /// writes the Committing lease and then the revert), so the worst case is <see cref="MaxPerCall"/> successes plus
    /// the remaining attempts, each possibly write-bearing. The elapsed time of each call is logged so the number can be
    /// tuned. It is stateless (no persisted "last attempted" marker on the staged submission): more than this many
    /// persistent refusals ahead of an item still delay it until a curator discards or fixes them, and each is reported
    /// with its refusal outcome.
    /// </summary>
    public const int MaxAttemptsPerCall = 150;

    /// <summary>The skip reason for items beyond <see cref="MaxPerCall"/> successes or <see cref="MaxAttemptsPerCall"/> attempts.</summary>
    public const string LeftForNextCall = "Left for the next call (per-call limit).";

    /// <summary>The skip reason for a supervised submitter's item: only its supervisor's approval commits it.</summary>
    public const string SupervisedSkipReason = "Supervised submission: committed by a supervisor after review.";

    /// <summary>The skip reason for a <c>supervisorCreates</c> pick the caller may not create.</summary>
    public const string SupervisorPickSkipReason =
        "Supervised pick: added by one of the submitter's supervisors, or an admin.";

    /// <summary>Stable log prefix (App Insights keys off it): the attempt cap was hit with no success, so refusals pin the window.</summary>
    public const string WindowPinnedLogPrefix = "BulkStagedCommitWindowPinned:";

    public async Task<IReadOnlyList<StagedBulkCommitItem>> CommitHighConfidence(
        string actorSubject,
        bool actorIsSupervisor,
        bool actorIsAdmin,
        IndexingContext indexingContext,
        CancellationToken cancellationToken = default)
    {
        var staged = await stagedSubmissionService.List(StagedSubmissionState.Staged, null, cancellationToken);
        var results = new List<StagedBulkCommitItem>();
        // Two items proposing the same new parent must share the one parent the first creates (not make two). A parent
        // is shared once a commit reports it created, including a refusal or a failure after the parent was written
        // (the committer turns a throw after the parent write into a Rejected outcome carrying the parent id, #1752;
        // the parent exists under its pre-allocated id and the first item's retry resumes onto it). A throw before the
        // parent was written escapes the committer and reports nothing, so nothing is shared.
        var createdParents = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        var attempted = 0;
        var succeeded = 0;
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        foreach (var item in staged.Where(x => x.Source == StagedSubmissionSource.Discovery))
        {
            var supervisorPick = item is { Submitter.Supervised: true, SupervisorCreates: true };
            var mayCreatePick = supervisorPick && actorIsSupervisor &&
                                StagedSubmissionCommitter.IsSupervisorAllowed(item, actorSubject, actorIsAdmin);
            var decision = TryBuildDecision(item, mayCreatePick, out var skipped);
            if (decision == null)
            {
                results.Add(new StagedBulkCommitItem(item.Id, false, SkippedReason: skipped));
                continue;
            }

            var newParentKey = NewParentKey(decision);
            if (newParentKey != null && createdParents.TryGetValue(newParentKey, out var sharedParent))
            {
                decision.ParentId = sharedParent;
                decision.NewParentName = null;
            }

            if (succeeded >= MaxPerCall || attempted >= MaxAttemptsPerCall)
            {
                results.Add(new StagedBulkCommitItem(item.Id, false, SkippedReason: LeftForNextCall));
                continue;
            }

            attempted++;
            try
            {
                var outcome = mayCreatePick
                    ? await stagedSubmissionCommitter.CommitAsSupervisor(
                        item.Id, item.ETag, decision, actorSubject, actorIsAdmin, indexingContext, cancellationToken)
                    : await stagedSubmissionCommitter.Commit(
                        item.Id, item.ETag, decision, actorSubject, indexingContext, cancellationToken);
                var result = new StagedBulkCommitItem(item.Id, true, outcome);
                results.Add(result);
                if (result.Succeeded)
                {
                    succeeded++;
                }

                if (newParentKey != null && outcome is { ParentCreated: true, ParentId: { } createdId })
                {
                    createdParents[newParentKey] = createdId;
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Bulk staged commit failed for {StagedSubmissionId}; the others continue.", item.Id);
                results.Add(new StagedBulkCommitItem(item.Id, true,
                    StagedCommitOutcome.Of(StagedCommitOutcomeKind.Rejected, "The commit failed; it can be retried.")));
            }
        }

        var leftForNextCall = results.Count(r => r.SkippedReason == LeftForNextCall);
        if (attempted >= MaxAttemptsPerCall && succeeded == 0)
        {
            logger.LogWarning(
                "{Prefix} {Attempted} attempts, none succeeded; {Left} items left for the next call (elapsed {ElapsedMs} ms).",
                WindowPinnedLogPrefix, attempted, leftForNextCall, stopwatch.ElapsedMilliseconds);
        }
        else
        {
            logger.LogInformation(
                "Bulk staged commit: {Attempted} attempts, {Succeeded} succeeded, {Left} left for the next call (elapsed {ElapsedMs} ms).",
                attempted, succeeded, leftForNextCall, stopwatch.ElapsedMilliseconds);
        }

        return results;
    }

    /// <summary>The message of an item sent without an ETag: it is skipped, never approved without the precondition.</summary>
    /// <summary>The message of an item the time budget left unstarted.</summary>
    public const string LeftForNextCallBudget = "Left for the next call (time budget spent); resend with the same ETag.";

    /// <summary>Stable log prefix (App Insights keys off it): a bulk approve spent its time budget and left items unstarted.</summary>
    public const string BudgetSpentLogPrefix = "BulkStagedApproveBudgetSpent:";

    public const string ETagRequiredMessage = "An ETag is required for each item; read the item again.";

    public async Task<IReadOnlyList<StagedBulkApproveItem>> ApproveSupervisorReviews(
        string approverSubject,
        bool approverIsAdmin,
        IReadOnlyList<StagedBulkApproveRequestItem> items,
        IndexingContext indexingContext,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(approverSubject);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(indexingContext);

        // A repeated id is approved once, with the first entry's ETag.
        var distinct = items.DistinctBy(x => x.Id).ToArray();
        if (distinct.Length > MaxPerCall)
        {
            throw new ArgumentException($"At most {MaxPerCall} distinct items may be approved in one call.", nameof(items));
        }

        var results = new List<StagedBulkApproveItem>(distinct.Length);
        var started = timeProvider.GetUtcNow();
        var budget = TimeSpan.FromSeconds(Math.Max(0, options.Value.BulkApproveBudgetSeconds));
        var attempted = 0;
        foreach (var item in distinct)
        {
            // The budget is checked only between items, so an item already started is never interrupted. The first item
            // always runs, so every call makes progress even with a zero budget.
            if (attempted > 0 && timeProvider.GetUtcNow() - started >= budget)
            {
                results.Add(new StagedBulkApproveItem(item.Id,
                    StagedCommitOutcome.Of(StagedCommitOutcomeKind.NotAttempted, LeftForNextCallBudget)));
                continue;
            }

            // The committer reads a null ETag as "no check". A bulk item must always name the ETag the supervisor saw, so a
            // blank one is skipped as a conflict instead of being forced through.
            if (string.IsNullOrWhiteSpace(item.ETag))
            {
                results.Add(new StagedBulkApproveItem(item.Id,
                    StagedCommitOutcome.Of(StagedCommitOutcomeKind.Conflict, ETagRequiredMessage)));
                continue;
            }

            attempted++;
            try
            {
                var outcome = await stagedSubmissionCommitter.ApproveSupervisorReview(
                    item.Id, item.ETag, approverSubject, approverIsAdmin, indexingContext, cancellationToken);
                results.Add(new StagedBulkApproveItem(item.Id, outcome));
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Bulk staged approve failed for {StagedSubmissionId}; the others continue.", item.Id);
                results.Add(new StagedBulkApproveItem(item.Id,
                    StagedCommitOutcome.Of(StagedCommitOutcomeKind.Rejected, "The approve failed; it can be retried.")));
            }
        }

        var elapsedMs = (long)(timeProvider.GetUtcNow() - started).TotalMilliseconds;
        var left = results.Count(r => r.Outcome.Outcome == StagedCommitOutcomeKind.NotAttempted);
        if (left > 0)
        {
            logger.LogWarning(
                "{Prefix} {Attempted} items attempted, {Left} left for the next call (budget {BudgetSeconds} s, elapsed {ElapsedMs} ms).",
                BudgetSpentLogPrefix, attempted, left, budget.TotalSeconds, elapsedMs);
        }
        else
        {
            logger.LogInformation(
                "Bulk staged approve: {Requested} items, {Committed} committed, {NotCommitted} not committed (elapsed {ElapsedMs} ms).",
                results.Count, results.Count(r => r.Succeeded), results.Count(r => !r.Succeeded), elapsedMs);
        }

        return results;
    }

    /// <summary>The one key a new parent is shared under (kind + trimmed name, case-insensitive); null when the decision names no new parent.</summary>
    private static string? NewParentKey(StagedSubmissionDecision decision) =>
        decision is { ParentId: null, ParentKind: { } kind, NewParentName: { } name }
            ? $"{kind}|{name.Trim()}"
            : null;

    private static StagedSubmissionDecision? TryBuildDecision(
        StagedSubmission item, bool mayCreatePick, out string? skippedReason)
    {
        skippedReason = null;
        if (item.Guess is not { Confidence: StagedSubmissionConfidence.High } guess)
        {
            skippedReason = "Not high confidence.";
            return null;
        }

        if (item.Scraped.Language?.Hold != null || item.Scraped.Identity is { Candidates.Length: > 0 })
        {
            skippedReason = "Needs a language or identity decision.";
            return null;
        }

        if (item.Submitter.Supervised && !mayCreatePick)
        {
            skippedReason = item.SupervisorCreates == true ? SupervisorPickSkipReason : SupervisedSkipReason;
            return null;
        }

        var decision = new StagedSubmissionDecision { Kind = guess.Kind };
        if (guess.Kind == ContentKind.Film)
        {
            return decision;
        }

        var parent = item.ProposedParent;
        switch (parent)
        {
            case { Mode: StagedSubmissionParentMode.Existing, Id: { } id }:
                decision.ParentKind = parent.Kind;
                decision.ParentId = id;
                return decision;
            case { Mode: StagedSubmissionParentMode.New, Draft: { } draft } when !string.IsNullOrWhiteSpace(draft.Name):
                decision.ParentKind = parent.Kind;
                decision.NewParentName = draft.Name.Trim();
                return decision;
            default:
                skippedReason = "The parent is not settled.";
                return null;
        }
    }
}
