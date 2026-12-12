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
    /// The most items one call commits, so a large backlog cannot run past the Functions timeout. The rest stay staged
    /// and are reported as left for the next call; calling again continues.
    /// </summary>
    public const int MaxPerCall = 50;

    public async Task<IReadOnlyList<StagedBulkCommitItem>> CommitHighConfidence(
        string actorSubject,
        IndexingContext indexingContext,
        CancellationToken cancellationToken = default)
    {
        var staged = await stagedSubmissionService.List(StagedSubmissionState.Staged, null, cancellationToken);
        var results = new List<StagedBulkCommitItem>();
        // Two items proposing the same new parent must share the one parent the first creates (not make two).
        var createdParents = new Dictionary<(StagedSubmissionParentKind, string), Guid>();
        foreach (var item in staged.Where(x => x.Source == StagedSubmissionSource.Discovery))
        {
            var decision = TryBuildDecision(item, out var skipped);
            if (decision == null)
            {
                results.Add(new StagedBulkCommitItem(item.Id, false, SkippedReason: skipped));
                continue;
            }

            if (decision.ParentId is null && decision.NewParentName is { } newName && decision.ParentKind is { } newKind
                && createdParents.TryGetValue((newKind, newName.ToLowerInvariant()), out var sharedParent))
            {
                decision.ParentId = sharedParent;
                decision.NewParentName = null;
            }

            if (results.Count(x => x.Attempted) >= MaxPerCall)
            {
                results.Add(new StagedBulkCommitItem(item.Id, false, SkippedReason: LeftForNextCall));
                continue;
            }

            try
            {
                var outcome = await stagedSubmissionCommitter.Commit(
                    item.Id, item.ETag, decision, actorSubject, indexingContext, cancellationToken);
                results.Add(new StagedBulkCommitItem(item.Id, true, outcome));
                if (outcome is { ParentCreated: true, ParentId: { } createdId }
                    && item.ProposedParent is { Mode: StagedSubmissionParentMode.New, Draft: { } draft })
                {
                    createdParents[(item.ProposedParent.Kind, draft.Name.Trim().ToLowerInvariant())] = createdId;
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

    public const string LeftForNextCall = "Left for the next call (per-call limit).";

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
