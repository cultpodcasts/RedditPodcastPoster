using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;

namespace RedditPodcastPoster.UrlSubmission.Staging;

/// <summary>
/// "Add all high-confidence" (#1211 / S9, proposal §4/§12): commits every Staged Discovery item whose guess is High
/// confidence and whose preselected kind and parent need no curator decision. Medium and Low items, items with a
/// language or identity hold, and items whose parent is ambiguous stay staged. Each item commits on its own through
/// the idempotent S7 committer, so a failure on one never rolls back the others.
/// </summary>
public interface IStagedSubmissionBulkCommitter
{
    Task<IReadOnlyList<StagedBulkCommitItem>> CommitHighConfidence(
        string actorSubject,
        IndexingContext indexingContext,
        CancellationToken cancellationToken = default);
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
    ILogger<StagedSubmissionBulkCommitter> logger) : IStagedSubmissionBulkCommitter
{
    /// <summary>
    /// The most items one call commits, so a large backlog cannot run past the Functions timeout. Only a commit that
    /// succeeds counts: a refused, conflicting or failed item stays Staged and is listed first on the next call, so
    /// counting it would let about <see cref="MaxPerCall"/> persistent refusals pin the window and starve every later
    /// item (#1753). The rest stay staged and are reported as left for the next call; calling again continues.
    /// </summary>
    public const int MaxPerCall = 50;

    /// <summary>
    /// The most commits one call attempts, successful or not, so a long run of refusals still cannot exhaust the
    /// Functions timeout or the Cosmos budget. It is stateless (no persisted "last attempted" marker on the staged
    /// submission): more than this many persistent refusals ahead of an item still delay it until a curator discards
    /// or fixes them, and each is reported with its refusal outcome.
    /// </summary>
    public const int MaxAttemptsPerCall = 150;

    /// <summary>The skip reason for items beyond <see cref="MaxPerCall"/> successes or <see cref="MaxAttemptsPerCall"/> attempts.</summary>
    public const string LeftForNextCall = "Left for the next call (per-call limit).";

    public async Task<IReadOnlyList<StagedBulkCommitItem>> CommitHighConfidence(
        string actorSubject,
        IndexingContext indexingContext,
        CancellationToken cancellationToken = default)
    {
        var staged = await stagedSubmissionService.List(StagedSubmissionState.Staged, null, cancellationToken);
        var results = new List<StagedBulkCommitItem>();
        // Two items proposing the same new parent must share the one parent the first creates (not make two). A parent
        // is shared once a commit reports it created, including a refusal after the parent was written (the parent
        // exists under its pre-allocated id and the first item's retry resumes onto it). A throw reports nothing, so
        // a same-name item after a thrown commit still creates its own parent (residual, see the rules test).
        var createdParents = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        var attempted = 0;
        var succeeded = 0;
        foreach (var item in staged.Where(x => x.Source == StagedSubmissionSource.Discovery))
        {
            var decision = TryBuildDecision(item, out var skipped);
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
                var outcome = await stagedSubmissionCommitter.Commit(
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

        return results;
    }

    /// <summary>The one key a new parent is shared under (kind + trimmed name, case-insensitive); null when the decision names no new parent.</summary>
    private static string? NewParentKey(StagedSubmissionDecision decision) =>
        decision is { ParentId: null, ParentKind: { } kind, NewParentName: { } name }
            ? $"{kind}|{name.Trim()}"
            : null;

    private static StagedSubmissionDecision? TryBuildDecision(StagedSubmission item, out string? skippedReason)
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
