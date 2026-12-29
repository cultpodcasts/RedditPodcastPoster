using Microsoft.Extensions.Logging;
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
/// The staged commit state machine (cultpodcasts/RedditPodcastPoster#1211 / S7, proposal §3.5). Commit ignores
/// <see cref="SubmitStagingOptions.Enabled"/> (#1844); supervised Add, supervisor approve and return need it on (#1849). Steps: an If-Match ETag and a Staged state; validate the kind for the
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
    IStagedSubmissionPostCommit postCommit,
    IOptions<SubmitStagingOptions> options,
    ILogger<StagedSubmissionCommitter> logger) : IStagedSubmissionCommitter
{
    /// <summary>How long a <c>Committing</c> lease is held before another attempt may resume it.</summary>
    public static readonly TimeSpan CommitLease = TimeSpan.FromMinutes(5);

    /// <summary>The <see cref="StagedSubmissionCommit.Error"/> code of a discard made by the re-check.</summary>
    public const string AlreadyExistsCode = "AlreadyExists";

    /// <summary>The message of the <c>Disabled</c> outcome of a supervised Add made while submitStaging is off (#1849).</summary>
    public const string SupervisedAddDisabledMessage =
        "Supervised review is not available: submitting for supervisor review needs submitStaging to be enabled.";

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

    public Task<StagedCommitOutcome> CommitAsSupervisor(
        Guid id,
        string? etag,
        StagedSubmissionDecision? decision,
        string actorSubject,
        bool actorIsAdmin,
        IndexingContext indexingContext,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(indexingContext);
        return CommitCore(id, etag, decision, actorSubject, indexingContext, fromApproval: false, cancellationToken,
            supervisorIsAdmin: actorIsAdmin);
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
        // Approve, return and the supervisor reads need the flag, so an item moved to review with it off could never be
        // read, approved or returned. Refuse before any read or write (#1849, option B).
        if (!options.Value.Enabled)
        {
            return StagedCommitOutcome.Of(StagedCommitOutcomeKind.Disabled, SupervisedAddDisabledMessage);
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

        if (!string.Equals(current.Submitter.Subject, submitterSubject, StringComparison.Ordinal))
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
        // Their own item may predate #2021 and not be flagged; only a supervised curator reaches this method.
        current.Submitter.Supervised = true;
        current.Submitter.Permission = "curate:supervised";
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
        bool approverIsAdmin,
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

        // A Committing item is an approved commit that crashed mid-write: the supervisor resumes it (CommitCore decides).
        if (current.State is not (StagedSubmissionState.AwaitingSupervisorReview or StagedSubmissionState.Committing))
        {
            return StagedCommitOutcome.Of(StagedCommitOutcomeKind.NotStaged);
        }

        if (!IsSupervisorAllowed(current, approverSubject, approverIsAdmin))
        {
            return StagedCommitOutcome.Of(StagedCommitOutcomeKind.NotPermitted, "This supervisor may not review this submission.");
        }

        return await CommitCore(id, etag, null, approverSubject, indexingContext, fromApproval: true, cancellationToken);
    }

    public async Task<StagedCommitOutcome> ReturnSupervisorReview(
        Guid id,
        string? etag,
        string approverSubject,
        bool approverIsAdmin,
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

        if (!IsSupervisorAllowed(current, approverSubject, approverIsAdmin))
        {
            return StagedCommitOutcome.Of(StagedCommitOutcomeKind.NotPermitted, "This supervisor may not review this submission.");
        }

        var kind = current.Decision?.Kind;
        current.Returns.Add(new StagedSubmissionReturn
        {
            ReturnedBySubject = approverSubject,
            ReturnedAt = DateTime.UtcNow,
            Reason = reason.Trim(),
        });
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
        CancellationToken cancellationToken,
        bool? supervisorIsAdmin = null)
    {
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

        // A supervised submission is committed only by its supervisor's approval, never by a direct commit (#1211).
        // A stage-only Discovery pick (#2253) has no Add to approve: its supervisor commits it directly.
        var supervisorCreates = current.SupervisorCreates == true && supervisorIsAdmin is { } isAdmin &&
                                IsSupervisorAllowed(current, actorSubject, isAdmin);
        if (!fromApproval && current.Submitter.Supervised && !supervisorCreates)
        {
            return StagedCommitOutcome.Of(
                StagedCommitOutcomeKind.NotPermitted,
                "A supervised submission is committed by a supervisor after review.");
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
        else
        {
            // Claim the expired lease with an ETag-guarded write before any catalogue write. A second resumer that read
            // the same expired lease loses the race and writes nothing; the winner's fresh StartedAt holds the lease.
            allocation!.StartedAt = DateTime.UtcNow;
            allocation.CommittedBy = actorSubject;
            allocation.Steps = [.. allocation.Steps, "resumed"];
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

        var writeRequest = new StagedCommitWriteRequest(
            current.SubmittedUrl,
            indexingContext,
            decision,
            allocation!.ParentId,
            IsNewParent(decision),
            allocation.ChildId,
            current.Scraped.Title,
            current.Scraped.Description,
            decision.NewParentName ?? current.ProposedParent?.Name,
            current.Choices);
        StagedCommitWriteResult result;
        try
        {
            result = await writer.Write(writeRequest, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException && writeRequest.NewParent)
        {
            if (!await NewParentWasWritten(decision, allocation.ParentId, exception))
            {
                throw;
            }

            // The writer threw after it wrote the new parent under its pre-allocated id. Keep the Committing lease and
            // report the parent, exactly as a refusal after the parent write does, so a bulk commit shares the parent
            // with a same-name item and this item's retry resumes onto it (#1752). A throw before the parent was
            // written is not caught here: it propagates and reports nothing.
            logger.LogError(exception, "Staged commit {ChildId} failed after its new parent {ParentId} was written; the lease is kept for a retry.", allocation.ChildId, allocation.ParentId);
            return new StagedCommitOutcome(StagedCommitOutcomeKind.Rejected, allocation.Kind, allocation.ParentId, allocation.ChildId,
                ParentCreated: true, Message: "The commit failed after the new parent was written; it can be retried.");
        }

        switch (result.Outcome)
        {
            case StagedCommitWriteOutcome.AlreadyExists when resuming && result.ExistingId == allocation!.ChildId:
                // The child this commit pre-allocated was written before a crash: this resume completes it, not a duplicate.
                break;
            case StagedCommitWriteOutcome.AlreadyExists:
                return await Discard(current, etagAfterAllocation, result.ExistingId, allocation!.ParentId, cancellationToken);
            case StagedCommitWriteOutcome.Rejected when result.ParentCreated:
                // A new parent was already written under its pre-allocated id: keep the lease so a retry resumes it.
                return new StagedCommitOutcome(StagedCommitOutcomeKind.Rejected, allocation!.Kind, allocation.ParentId, allocation.ChildId,
                    ParentCreated: true, Message: result.Message);
            case StagedCommitWriteOutcome.Rejected:
                return await Revert(current, etagAfterAllocation, result.Message, fromApproval, cancellationToken,
                    result.ClaimantId, result.ClaimantKind);
        }

        allocation!.ParentCreated = result.ParentCreated;
        var extraUrls = ExtraStoredUrls(current);
        if (extraUrls.Length > 0)
        {
            // The attach loop does external lookups, so the Committing lease is renewed first (ETag-guarded): a slow
            // attach must not let a second resumer claim the item while this one is still writing. A lost race means
            // another commit owns the item now; the catalogue write stands and a retry resumes it as an upsert.
            allocation.StartedAt = DateTime.UtcNow;
            var renewed = await repository.TryReplace(current, etagAfterAllocation!, cancellationToken);
            if (renewed is null)
            {
                return StagedCommitOutcome.Of(StagedCommitOutcomeKind.Conflict);
            }

            etagAfterAllocation = renewed;
        }

        var urls = await AttachStoredUrls(current, extraUrls, writeRequest, cancellationToken);
        allocation.Urls = urls.Length == 0 ? null : urls;
        allocation.CompletedAt = DateTime.UtcNow;
        allocation.Steps = [.. allocation.Steps, "written"];
        allocation.Error = null;
        var postCommitResult = await RunPostCommitBestEffort(allocation, cancellationToken);
        if (postCommitResult.Indexed)
        {
            allocation.Steps = [.. allocation.Steps, "indexed"];
        }

        if (postCommitResult.HeroChecked)
        {
            allocation.Steps = [.. allocation.Steps, "heroChecked"];
        }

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
            result.ParentCreated,
            Urls: allocation.Urls);
    }

    /// <summary>Every stored URL except the submitted one, each once (a duplicate or the submitted URL inside the list is ignored).</summary>
    private static string[] ExtraStoredUrls(StagedSubmission current)
    {
        var submitted = StagedSubmissionUrlNormaliser.Normalise(current.SubmittedUrl);
        return (current.NormalisedUrls ?? [])
            .Where(url => !string.Equals(url, submitted, StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// Attaches every stored URL other than the submitted one to the committed item (#1686, Jon option A): dropping them
    /// would lose a discovered item's Apple or YouTube link. Each URL gets its own outcome and none can undo the commit.
    /// A URL the catalogue already holds is decided here from its owner (this item: attached, another item: conflict);
    /// an unowned URL goes to the writer, which enriches this item through the normal submit path. A retry that resumes
    /// a crashed commit finds the URLs already on the item and reports them attached, so every step is idempotent.
    /// </summary>
    private async Task<StagedSubmissionCommitUrl[]> AttachStoredUrls(
        StagedSubmission current,
        string[] extras,
        StagedCommitWriteRequest writeRequest,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(Math.Max(0, options.Value.UrlAttachBudgetSeconds));
        var results = new List<StagedSubmissionCommitUrl>(extras.Length);
        foreach (var stored in extras)
        {
            if (DateTime.UtcNow >= deadline)
            {
                var notReached = new StagedSubmissionCommitUrl
                {
                    Url = stored,
                    Outcome = StagedSubmissionUrlOutcome.Failed,
                    Message = "Not attempted: the time allowed for attaching URLs ran out. It can be added later."
                };
                logger.LogWarning("Staged commit {StagedSubmissionId}: URL {Url} was {Outcome}: {Message}",
                    current.Id, notReached.Url, notReached.Outcome, notReached.Message);
                results.Add(notReached);
                continue;
            }

            if (!Uri.TryCreate(stored, UriKind.Absolute, out var url))
            {
                results.Add(new StagedSubmissionCommitUrl
                {
                    Url = stored, Outcome = StagedSubmissionUrlOutcome.Failed, Message = "The stored URL is not a valid absolute URL."
                });
                continue;
            }

            var result = await AttachStoredUrl(url, writeRequest, cancellationToken);
            if (result.Outcome != StagedSubmissionUrlOutcome.Attached)
            {
                logger.LogWarning("Staged commit {StagedSubmissionId}: URL {Url} was {Outcome}: {Message}",
                    current.Id, result.Url, result.Outcome, result.Message);
            }

            results.Add(result);
        }

        return [.. results];
    }

    private async Task<StagedSubmissionCommitUrl> AttachStoredUrl(
        Uri url,
        StagedCommitWriteRequest writeRequest,
        CancellationToken cancellationToken)
    {
        try
        {
            var owner = await ownershipGuard.FindOwner(url, cancellationToken);
            if (owner != null)
            {
                var onThisItem = owner.PlayableId == writeRequest.ChildId;
                return new StagedSubmissionCommitUrl
                {
                    Url = url.ToString(),
                    Outcome = onThisItem ? StagedSubmissionUrlOutcome.Attached : StagedSubmissionUrlOutcome.Conflict,
                    Message = onThisItem ? null : "The URL already belongs to a different item."
                };
            }

            return await writer.AttachUrl(writeRequest, url, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new StagedSubmissionCommitUrl
            {
                Url = url.ToString(), Outcome = StagedSubmissionUrlOutcome.Failed, Message = exception.Message
            };
        }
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

        if (current.Choices is { IsEmpty: false } && decision.Kind != ContentKind.Episode)
        {
            return StagedCommitOutcome.Of(
                StagedCommitOutcomeKind.InvalidDecision,
                "Curator choices apply to podcast episodes only; clear them first.");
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

    /// <summary>
    /// True when the pre-allocated new parent now exists in the catalogue. A failed lookup counts as not written, so the
    /// original exception propagates unchanged.
    /// </summary>
    private async Task<bool> NewParentWasWritten(StagedSubmissionDecision decision, Guid? parentId, Exception writeException)
    {
        if (parentId is not { } id || decision.ParentKind is not { } kind)
        {
            return false;
        }

        try
        {
            if (kind == StagedSubmissionParentKind.Podcast)
            {
                return await podcasts.GetPodcast(id) is not null;
            }

            var catalogueKind = kind == StagedSubmissionParentKind.TvShow
                ? CatalogueParentKind.TvShow
                : CatalogueParentKind.NewsOrganisation;
            return await catalogueParentLookup.FindById(catalogueKind, id) is not null;
        }
        catch (Exception lookupException) when (lookupException is not OperationCanceledException)
        {
            logger.LogWarning(lookupException, "Could not check whether new parent {ParentId} was written after {WriteError}.", id, writeException.GetType().Name);
            return false;
        }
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
        bool fromApproval,
        CancellationToken cancellationToken,
        Guid? claimantId = null,
        StagedSubmissionClaimantKind? claimantKind = null)
    {
        // Nothing was written, so the commit's ids are dropped. A supervised approval that is refused keeps the
        // supervisor gate: the item returns to AwaitingSupervisorReview with its decision, never to Staged.
        var keepSupervisorReview = fromApproval && current.Submitter.Supervised;
        current.State = keepSupervisorReview ? StagedSubmissionState.AwaitingSupervisorReview : StagedSubmissionState.Staged;
        current.Commit = null;
        if (!keepSupervisorReview)
        {
            current.Decision = null;
        }

        var written = await repository.TryReplace(current, etag!, cancellationToken);
        return written is null
            ? StagedCommitOutcome.Of(StagedCommitOutcomeKind.Conflict)
            : new StagedCommitOutcome(StagedCommitOutcomeKind.Rejected, Message: message,
                ClaimantId: claimantId, ClaimantKind: claimantKind);
    }

    /// <summary>
    /// Runs the post-commit index and hero steps. A throw is logged and reported as nothing done: the catalogue write
    /// has already happened, so the commit stays Committed and the steps are not retried by this attempt.
    /// </summary>
    private async Task<StagedPostCommitResult> RunPostCommitBestEffort(StagedSubmissionCommit allocation, CancellationToken cancellationToken)
    {
        var item = new StagedCommittedItem(allocation.Kind, allocation.ParentKind, allocation.ParentId, allocation.ChildId);
        try
        {
            return await postCommit.RunAsync(item, cancellationToken) ?? new StagedPostCommitResult(Indexed: false, HeroChecked: false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Post-commit index and hero steps failed for staged commit {ChildId}; the item stays committed.", allocation.ChildId);
            return new StagedPostCommitResult(Indexed: false, HeroChecked: false);
        }
    }

    private static StagedCommitOutcome Finished(StagedCommitOutcomeKind outcome, StagedSubmission current) =>
        new(outcome, current.Commit?.Kind, current.Commit?.ParentId, current.Commit?.ChildId, current.Commit?.ParentCreated ?? false,
            Urls: current.Commit?.Urls);

    private static bool IsEtagMismatch(string? etag, StagedSubmission current) =>
        etag is not null && !string.Equals(etag, current.ETag, StringComparison.Ordinal);

    private static bool IsLeaseExpired(StagedSubmissionCommit? commit) =>
        commit is null || DateTime.UtcNow - UtcDateTimes.ToUtc(commit.StartedAt) > CommitLease;

    internal static bool IsSupervisorAllowed(StagedSubmission current, string approverSubject, bool approverIsAdmin)
    {
        var subjects = current.Submitter.SupervisorSubjects;
        return approverIsAdmin || subjects is null || subjects.Length == 0 || subjects.Contains(approverSubject, StringComparer.Ordinal);
    }

    private static bool IsFilm(StagedSubmissionDecision decision) => decision.Kind == ContentKind.Film;

    private static bool IsNewParent(StagedSubmissionDecision decision) =>
        !IsFilm(decision) && decision.ParentId is null;
}
