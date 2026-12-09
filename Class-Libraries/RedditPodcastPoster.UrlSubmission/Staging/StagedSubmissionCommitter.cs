using Microsoft.Extensions.Options;
using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.Serialization;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Languages;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.UrlSubmission.Submitters;

namespace RedditPodcastPoster.UrlSubmission.Staging;

/// <summary>
/// The staged commit state machine (cultpodcasts/RedditPodcastPoster#1211 / S7, proposal §3.5), behind
/// <see cref="SubmitStagingOptions.Enabled"/>. Steps: an If-Match ETag and a Staged state; validate the kind for the
/// URL, the parent (exists and is not removed) and the language and identity answers; pre-allocate the parent and
/// child ids on the document as <c>Committing</c> (ETag-guarded); re-check the catalogue (an existing owner discards
/// the item as <c>AlreadyExists</c>); write through <see cref="IStagedSubmissionCommitWriter"/>; then <c>Committed</c>.
/// <para>
/// A <c>Committing</c> document older than <see cref="CommitLease"/> is resumable and reuses its ids, so every write
/// is an upsert by id. A SupervisedCurator's Add stores the decisions and moves the item to
/// <c>AwaitingSupervisorReview</c>; a supervisor's approve runs this same commit, return sends it back to Staged.
/// Every method returns a command outcome, never the document.
/// </para>
/// </summary>
public sealed class StagedSubmissionCommitter(
    IStagedSubmissionRepository repository,
    IPodcastRepository podcasts,
    ICatalogueParentLookup catalogueParentLookup,
    ICatalogueOwnershipGuard ownershipGuard,
    IStagedSubmissionCommitWriter writer,
    IOptions<SubmitStagingOptions> options) : IStagedSubmissionCommitter
{
    /// <summary>How long a <c>Committing</c> lease is held before another attempt may resume it.</summary>
    public static readonly TimeSpan CommitLease = TimeSpan.FromMinutes(5);

    /// <summary>The <see cref="StagedSubmissionCommit.Error"/> code of a discard made by the re-check.</summary>
    public const string AlreadyExistsCode = "AlreadyExists";

    public Task<StagedCommitOutcome> Commit(
        Guid id,
        string? etag,
        StagedSubmissionDecision? decision,
        string actorSubject,
        IndexingContext indexingContext,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(indexingContext);
        return CommitCore(id, etag, decision, actorSubject, indexingContext, fromApproval: false, cancellationToken);
    }

    public async Task<StagedCommitOutcome> SubmitForSupervisorReview(
        Guid id,
        string? etag,
        string submitterSubject,
        StagedSubmissionDecision decision,
        IReadOnlyList<string>? supervisorSubjects,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(decision);
        if (!options.Value.Enabled)
        {
            return StagedCommitOutcome.Of(StagedCommitOutcomeKind.Disabled);
        }

        var current = await repository.GetById(id, cancellationToken);
        if (current is null)
        {
            return StagedCommitOutcome.Of(StagedCommitOutcomeKind.NotFound);
        }

        if (IsEtagMismatch(etag, current) || current.ETag is null)
        {
            return StagedCommitOutcome.Of(StagedCommitOutcomeKind.Conflict);
        }

        if (current.State != StagedSubmissionState.Staged)
        {
            return StagedCommitOutcome.Of(StagedCommitOutcomeKind.NotStaged);
        }

        if (!current.Submitter.Supervised || !string.Equals(current.Submitter.Subject, submitterSubject, StringComparison.Ordinal))
        {
            return StagedCommitOutcome.Of(StagedCommitOutcomeKind.NotPermitted, "Only the supervised curator who staged it can send it for review.");
        }

        var refusal = await ValidateDecision(current, decision, cancellationToken);
        if (refusal != null)
        {
            return refusal;
        }

        current.Decision = decision;
        current.State = StagedSubmissionState.AwaitingSupervisorReview;
        // Captured at submit, as on a discovery hold: an empty list means any supervisor may review.
        current.Submitter.SupervisorSubjects = supervisorSubjects is { Count: > 0 } ? supervisorSubjects.ToArray() : null;
        var written = await repository.TryReplace(current, current.ETag, cancellationToken);
        return written is null
            ? StagedCommitOutcome.Of(StagedCommitOutcomeKind.Conflict)
            : new StagedCommitOutcome(StagedCommitOutcomeKind.AwaitingSupervisorReview, decision.Kind);
    }

    public async Task<StagedCommitOutcome> ApproveSupervisorReview(
        Guid id,
        string? etag,
        string approverSubject,
        IndexingContext indexingContext,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(indexingContext);
        if (!options.Value.Enabled)
        {
            return StagedCommitOutcome.Of(StagedCommitOutcomeKind.Disabled);
        }

        var current = await repository.GetById(id, cancellationToken);
        if (current is null)
        {
            return StagedCommitOutcome.Of(StagedCommitOutcomeKind.NotFound);
        }

        if (IsEtagMismatch(etag, current))
        {
            return StagedCommitOutcome.Of(StagedCommitOutcomeKind.Conflict);
        }

        if (current.State != StagedSubmissionState.AwaitingSupervisorReview)
        {
            return StagedCommitOutcome.Of(StagedCommitOutcomeKind.NotStaged);
        }

        if (!IsSupervisorAllowed(current, approverSubject))
        {
            return StagedCommitOutcome.Of(StagedCommitOutcomeKind.NotPermitted, "This supervisor may not review this submission.");
        }

        return await CommitCore(id, etag, null, approverSubject, indexingContext, fromApproval: true, cancellationToken);
    }

    public async Task<StagedCommitOutcome> ReturnSupervisorReview(
        Guid id,
        string? etag,
        string approverSubject,
        string reason,
        CancellationToken cancellationToken = default)
    {
        if (!options.Value.Enabled)
        {
            return StagedCommitOutcome.Of(StagedCommitOutcomeKind.Disabled);
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            return StagedCommitOutcome.Of(StagedCommitOutcomeKind.ReasonRequired);
        }

        var current = await repository.GetById(id, cancellationToken);
        if (current is null)
        {
            return StagedCommitOutcome.Of(StagedCommitOutcomeKind.NotFound);
        }

        if (IsEtagMismatch(etag, current) || current.ETag is null)
        {
            return StagedCommitOutcome.Of(StagedCommitOutcomeKind.Conflict);
        }

        if (current.State != StagedSubmissionState.AwaitingSupervisorReview)
        {
            return StagedCommitOutcome.Of(StagedCommitOutcomeKind.NotStaged);
        }

        if (!IsSupervisorAllowed(current, approverSubject))
        {
            return StagedCommitOutcome.Of(StagedCommitOutcomeKind.NotPermitted, "This supervisor may not review this submission.");
        }

        var kind = current.Decision?.Kind;
        current.State = StagedSubmissionState.Staged;
        current.Decision = null;
        var written = await repository.TryReplace(current, current.ETag, cancellationToken);
        return written is null
            ? StagedCommitOutcome.Of(StagedCommitOutcomeKind.Conflict)
            : new StagedCommitOutcome(StagedCommitOutcomeKind.Returned, kind);
    }

    private async Task<StagedCommitOutcome> CommitCore(
        Guid id,
        string? etag,
        StagedSubmissionDecision? requested,
        string actorSubject,
        IndexingContext indexingContext,
        bool fromApproval,
        CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            return StagedCommitOutcome.Of(StagedCommitOutcomeKind.Disabled);
        }

        var current = await repository.GetById(id, cancellationToken);
        if (current is null)
        {
            return StagedCommitOutcome.Of(StagedCommitOutcomeKind.NotFound);
        }

        if (IsEtagMismatch(etag, current) || current.ETag is null)
        {
            return StagedCommitOutcome.Of(StagedCommitOutcomeKind.Conflict);
        }

        var resuming = false;
        switch (current.State)
        {
            case StagedSubmissionState.Committed:
                return Finished(StagedCommitOutcomeKind.AlreadyCommitted, current);
            case StagedSubmissionState.Discarded when current.Commit?.Error == AlreadyExistsCode:
                return Finished(StagedCommitOutcomeKind.AlreadyExists, current);
            case StagedSubmissionState.Discarded:
            case StagedSubmissionState.AwaitingSupervisorReview when !fromApproval:
            case StagedSubmissionState.Staged when fromApproval:
                return StagedCommitOutcome.Of(StagedCommitOutcomeKind.NotStaged);
            case StagedSubmissionState.Committing when !IsLeaseExpired(current.Commit):
                return StagedCommitOutcome.Of(StagedCommitOutcomeKind.InProgress);
            case StagedSubmissionState.Committing:
                resuming = true;
                break;
        }

        if (resuming && current.Commit is null)
        {
            return StagedCommitOutcome.Of(StagedCommitOutcomeKind.NotStaged);
        }

        // A resumed attempt reuses the decision it validated and the ids it pre-allocated.
        var decision = resuming ? current.Decision : requested ?? current.Decision;
        if (decision is null)
        {
            return StagedCommitOutcome.Of(StagedCommitOutcomeKind.DecisionRequired, "A kind, parent and gate answers are required to commit.");
        }

        if (!resuming)
        {
            var refusal = await ValidateDecision(current, decision, cancellationToken);
            if (refusal != null)
            {
                return refusal;
            }
        }

        var etagAfterAllocation = current.ETag;
        var allocation = current.Commit;
        if (!resuming)
        {
            allocation = new StagedSubmissionCommit
            {
                Kind = decision.Kind,
                ParentKind = decision.ParentKind,
                ParentId = IsFilm(decision) ? null : decision.ParentId ?? Guid.NewGuid(),
                ChildId = Guid.NewGuid(),
                CommittedBy = actorSubject,
                StartedAt = DateTime.UtcNow,
                Steps = ["allocated"]
            };
            current.Decision = decision;
            current.Commit = allocation;
            current.State = StagedSubmissionState.Committing;
            etagAfterAllocation = await repository.TryReplace(current, current.ETag!, cancellationToken);
            if (etagAfterAllocation is null)
            {
                return StagedCommitOutcome.Of(StagedCommitOutcomeKind.Conflict);
            }
        }

        // Re-check: the catalogue may have gained this URL since it was staged (indexer or discovery).
        var owner = await ownershipGuard.FindOwner(current.SubmittedUrl, cancellationToken);
        var ownedByThisCommit = resuming && owner?.PlayableId == allocation!.ChildId;
        if (owner != null && !ownedByThisCommit)
        {
            return await Discard(current, etagAfterAllocation, owner.PlayableId, owner.ParentId, cancellationToken);
        }

        var result = await writer.Write(
            new StagedCommitWriteRequest(
                current.SubmittedUrl,
                indexingContext,
                decision,
                allocation!.ParentId,
                IsNewParent(decision),
                allocation.ChildId,
                current.Scraped.Title,
                current.Scraped.Description,
                decision.NewParentName ?? current.ProposedParent?.Name),
            cancellationToken);

        switch (result.Outcome)
        {
            case StagedCommitWriteOutcome.AlreadyExists:
                return await Discard(current, etagAfterAllocation, result.ExistingId, allocation.ParentId, cancellationToken);
            case StagedCommitWriteOutcome.Rejected when result.ParentCreated:
                // A new parent was already written under its pre-allocated id: keep the lease so a retry resumes it.
                return StagedCommitOutcome.Of(StagedCommitOutcomeKind.Rejected, result.Message);
            case StagedCommitWriteOutcome.Rejected:
                return await Revert(current, etagAfterAllocation, result.Message, cancellationToken);
        }

        allocation.ParentCreated = result.ParentCreated;
        allocation.CompletedAt = DateTime.UtcNow;
        allocation.Steps = [.. allocation.Steps, "written"];
        allocation.Error = null;
        current.State = StagedSubmissionState.Committed;
        var committed = await repository.TryReplace(current, etagAfterAllocation, cancellationToken);
        if (committed is null)
        {
            // The catalogue is written. A retry sees a Committing lease and resumes it as an idempotent upsert.
            return StagedCommitOutcome.Of(StagedCommitOutcomeKind.Conflict);
        }

        return new StagedCommitOutcome(
            StagedCommitOutcomeKind.Committed,
            allocation.Kind,
            allocation.ParentId,
            allocation.ChildId,
            result.ParentCreated);
    }

    /// <summary>
    /// Validates the decision against the URL, the stored scrape and the parent, without writing. Returns the refusal,
    /// or null when the decision may be committed.
    /// </summary>
    private async Task<StagedCommitOutcome?> ValidateDecision(
        StagedSubmission current,
        StagedSubmissionDecision decision,
        CancellationToken cancellationToken)
    {
        var kindRefusal = KindRefusal(decision, current.SubmittedUrl);
        if (kindRefusal != null)
        {
            return StagedCommitOutcome.Of(StagedCommitOutcomeKind.InvalidDecision, kindRefusal);
        }

        if (current.Scraped.Language?.Hold != null)
        {
            var language = CatalogueLanguageChoices.Parse(decision.Language);
            if (language == CatalogueLanguageChoice.Cancel)
            {
                return StagedCommitOutcome.Of(StagedCommitOutcomeKind.Cancelled);
            }

            if (language == CatalogueLanguageChoice.Unset)
            {
                return StagedCommitOutcome.Of(StagedCommitOutcomeKind.DecisionRequired, "The language must be confirmed.");
            }
        }

        if (current.Scraped.Identity is { Candidates.Length: > 0 } identity)
        {
            var choice = CatalogueIdentityChoices.Parse(decision.Identity);
            if (choice == CatalogueIdentityChoice.Cancel)
            {
                return StagedCommitOutcome.Of(StagedCommitOutcomeKind.Cancelled);
            }

            if (choice == CatalogueIdentityChoice.Unset)
            {
                return StagedCommitOutcome.Of(StagedCommitOutcomeKind.DecisionRequired, "The identity must be confirmed.");
            }

            if (choice == CatalogueIdentityChoice.Select
                && !identity.Candidates.Any(candidate => candidate.Key == decision.SelectedIdentityKey))
            {
                return StagedCommitOutcome.Of(StagedCommitOutcomeKind.InvalidDecision, "The selected identity is not one of the candidates.");
            }
        }

        if (decision.Kind != ContentKind.Film && decision.ParentId is { } existingId)
        {
            return await CheckExistingParent(decision.ParentKind!.Value, existingId, cancellationToken);
        }

        return null;
    }

    private static string? KindRefusal(StagedSubmissionDecision decision, Uri url)
    {
        const string episodeLink = "An episode needs a Spotify, YouTube or Apple podcast link.";
        const string fileUnder = "Only a Spotify, YouTube, Apple Podcasts or a recognised streaming link can be filed under a parent.";
        return decision.Kind switch
        {
            ContentKind.Film when decision.ParentKind != null || decision.ParentId != null || !string.IsNullOrWhiteSpace(decision.NewParentName)
                => "A film has no parent.",
            ContentKind.Film => null,
            ContentKind.Episode when !UrlSubmitter.IsPodcastPlatformUrl(url) => episodeLink,
            ContentKind.Episode when decision.ParentKind != StagedSubmissionParentKind.Podcast => "An episode belongs to a podcast.",
            ContentKind.TvShowEpisode when !UrlSubmitter.CanFileUnderCatalogueParent(url) => fileUnder,
            ContentKind.TvShowEpisode when decision.ParentKind != StagedSubmissionParentKind.TvShow => "A TV episode belongs to a TV show.",
            ContentKind.NewsReport when !UrlSubmitter.CanFileUnderCatalogueParent(url) => fileUnder,
            ContentKind.NewsReport when decision.ParentKind is not (StagedSubmissionParentKind.NewsOrganisation or StagedSubmissionParentKind.NewsShow)
                => "A news report belongs to a news organisation or news show.",
            _ when decision.ParentId is null && decision.ParentKind == StagedSubmissionParentKind.NewsShow
                => "A news show is never created here; choose an existing one.",
            ContentKind.Episode or ContentKind.TvShowEpisode or ContentKind.NewsReport => null,
            _ => "Unknown kind."
        };
    }

    private async Task<StagedCommitOutcome?> CheckExistingParent(
        StagedSubmissionParentKind kind,
        Guid parentId,
        CancellationToken cancellationToken)
    {
        if (kind == StagedSubmissionParentKind.Podcast)
        {
            var podcast = await podcasts.GetPodcast(parentId);
            if (podcast is null)
            {
                return StagedCommitOutcome.Of(StagedCommitOutcomeKind.ParentNotFound);
            }

            return podcast.IsRemoved() ? StagedCommitOutcome.Of(StagedCommitOutcomeKind.ParentRemoved) : null;
        }

        var catalogueKind = kind switch
        {
            StagedSubmissionParentKind.TvShow => CatalogueParentKind.TvShow,
            StagedSubmissionParentKind.NewsOrganisation => CatalogueParentKind.NewsOrganisation,
            _ => CatalogueParentKind.NewsShow
        };
        var match = await catalogueParentLookup.FindById(catalogueKind, parentId);
        if (match is null)
        {
            return StagedCommitOutcome.Of(StagedCommitOutcomeKind.ParentNotFound);
        }

        return match.IsRemoved ? StagedCommitOutcome.Of(StagedCommitOutcomeKind.ParentRemoved) : null;
    }

    private async Task<StagedCommitOutcome> Discard(
        StagedSubmission current,
        string? etag,
        Guid? existingId,
        Guid? parentId,
        CancellationToken cancellationToken)
    {
        // The link is the catalogue item that already holds the URL, so a later GET can show it.
        current.State = StagedSubmissionState.Discarded;
        current.DiscardReason = "Already in the catalogue.";
        current.Commit!.Error = AlreadyExistsCode;
        current.Commit.ChildId = existingId ?? current.Commit.ChildId;
        current.Commit.ParentId = parentId ?? current.Commit.ParentId;
        current.Commit.Steps = [.. current.Commit.Steps, "rechecked"];
        var written = await repository.TryReplace(current, etag!, cancellationToken);
        return written is null
            ? StagedCommitOutcome.Of(StagedCommitOutcomeKind.Conflict)
            : Finished(StagedCommitOutcomeKind.AlreadyExists, current);
    }

    private async Task<StagedCommitOutcome> Revert(
        StagedSubmission current,
        string? etag,
        string? message,
        CancellationToken cancellationToken)
    {
        // Nothing was written, so the item returns to Staged and a new commit may allocate fresh ids.
        current.State = StagedSubmissionState.Staged;
        current.Commit = null;
        current.Decision = null;
        var written = await repository.TryReplace(current, etag!, cancellationToken);
        return written is null
            ? StagedCommitOutcome.Of(StagedCommitOutcomeKind.Conflict)
            : StagedCommitOutcome.Of(StagedCommitOutcomeKind.Rejected, message);
    }

    private static StagedCommitOutcome Finished(StagedCommitOutcomeKind outcome, StagedSubmission current) =>
        new(outcome, current.Commit?.Kind, current.Commit?.ParentId, current.Commit?.ChildId, current.Commit?.ParentCreated ?? false);

    private static bool IsEtagMismatch(string? etag, StagedSubmission current) =>
        etag is not null && !string.Equals(etag, current.ETag, StringComparison.Ordinal);

    private static bool IsLeaseExpired(StagedSubmissionCommit? commit) =>
        commit is null || DateTime.UtcNow - UtcDateTimes.ToUtc(commit.StartedAt) > CommitLease;

    private static bool IsSupervisorAllowed(StagedSubmission current, string approverSubject)
    {
        var subjects = current.Submitter.SupervisorSubjects;
        return subjects is null || subjects.Length == 0 || subjects.Contains(approverSubject, StringComparer.Ordinal);
    }

    private static bool IsFilm(StagedSubmissionDecision decision) => decision.Kind == ContentKind.Film;

    private static bool IsNewParent(StagedSubmissionDecision decision) =>
        !IsFilm(decision) && decision.ParentId is null;
}
