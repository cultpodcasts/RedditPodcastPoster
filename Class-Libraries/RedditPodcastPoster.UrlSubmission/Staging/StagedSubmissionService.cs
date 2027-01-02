using RedditPodcastPoster.PodcastServices.Spotify;
using RedditPodcastPoster.UrlSubmission.Exceptions;
using RedditPodcastPoster.PodcastServices.Abstractions.Exceptions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Planning;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.UrlSubmission.Submitters;

namespace RedditPodcastPoster.UrlSubmission.Staging;

/// <summary>
/// Stage, duplicate detection, get, list and discard for staged submissions (#1211 / S6). Behind
/// <see cref="SubmitStagingOptions.Enabled"/>: with it off, <see cref="Stage"/> is today's immediate submit.
/// <para>
/// <see cref="Stage"/> runs the owner route, the by-name parent lookups and the S3 guess
/// (<see cref="SubmitContentClassifier.Guess"/>, then <see cref="SubmitProposedParentResolver.Propose"/>), then the S4
/// plan (<see cref="SubmitOptions.PlanOnly"/>), and writes only the <see cref="StagedSubmission"/>. A language or
/// identity gate is stored on the document instead of being returned as a decision. Enrich, already-exists and
/// removed results have no plan and stay immediate.
/// </para>
/// </summary>
public sealed partial class StagedSubmissionService(
    IStagedSubmissionRepository repository,
    IUrlSubmitter urlSubmitter,
    IUrlCategoriser urlCategoriser,
    IEpisodeUrlRouter episodeUrlRouter,
    IPodcastRepository podcasts,
    ITvShowRepository tvShows,
    INewsOrganisationRepository newsOrganisations,
    IStagedSubmissionClaimStore claimStore,
    IUrlMembershipLookup urlMembershipLookup,
    IOptions<SubmitStagingOptions> options,
    ILogger<StagedSubmissionService> logger) : IStagedSubmissionService
{
    private const int KeepAttempts = 3;

    /// <summary>Why a waiting item was closed by a curator's own submit of its link (#2339).</summary>
    public const string SupersededReason = "Added by a curator's own submit of this link.";

    private const string NothingToStageMessage =
        "This link could not be staged: nothing was found to add. Submit it as a curator to see why.";

    public Task<StageOutcome> StagePromoted(
        Uri url,
        StagedSubmissionSubmitter submitter,
        IndexingContext indexingContext,
        SubmitOptions submitOptions,
        CancellationToken cancellationToken = default) =>
        options.Value.Enabled
            ? StageCore(url, [url], StagedSubmissionSource.SignedOutQueue, null, submitter, indexingContext,
                submitOptions, cancellationToken)
            : Task.FromResult(new StageOutcome(StageOutcomeKind.Disabled));

    public Task<StageOutcome> Stage(
        Uri url,
        StagedSubmissionSubmitter submitter,
        IndexingContext indexingContext,
        SubmitOptions submitOptions,
        CancellationToken cancellationToken = default) =>
        StageCore(url, [url], StagedSubmissionSource.Website, null, submitter, indexingContext, submitOptions,
            cancellationToken);

    public Task<StageOutcome> StageDiscovery(
        Guid discoveryResultId,
        IReadOnlyList<Uri> urls,
        StagedSubmissionSubmitter submitter,
        IndexingContext indexingContext,
        SubmitOptions submitOptions,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(urls);
        if (urls.Count == 0)
        {
            throw new ArgumentException("A discovery result needs at least one URL to stage.", nameof(urls));
        }

        // The first URL is the primary one the plan is built from; all of them go on the one document (#1686).
        return StageCore(urls[0], urls, StagedSubmissionSource.Discovery, discoveryResultId, submitter,
            indexingContext, submitOptions, cancellationToken);
    }

    /// <summary>A supervised curator's submit that cannot be staged: nothing is written (#2021).</summary>
    public const string SupervisedNotStagedMessage =
        "Nothing was submitted: this link is already in the catalogue or would change it, and a supervised curator cannot.";

    /// <summary>A supervised curator's link that only a full curator can submit.</summary>
    public const string SupervisedNeedsCuratorMessage =
        "Nothing was submitted: a curator must submit this link.";

    private async Task<StageOutcome> StageCore(
        Uri url,
        IReadOnlyList<Uri> allUrls,
        StagedSubmissionSource source,
        Guid? discoveryResultId,
        StagedSubmissionSubmitter submitter,
        IndexingContext indexingContext,
        SubmitOptions submitOptions,
        CancellationToken cancellationToken,
        PromoteTrace? trace = null)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(submitter);
        ArgumentNullException.ThrowIfNull(submitOptions);

        // #2021: a supervised curator's website submit never runs the persisting submit, and nor does their Discovery
        // pick (#2253, StageOnly). A supervisor applying a held submission still may.
        var mayNotPersist = submitOptions.StageOnly ||
                            (submitter.Supervised && source == StagedSubmissionSource.Website);

        if (!options.Value.Enabled)
        {
            return mayNotPersist
                ? StageOutcome.Rejected(SupervisedNotStagedMessage)
                : StageOutcome.Immediate(await urlSubmitter.Submit(url, indexingContext, submitOptions));
        }

        if (BbcNewsSubmitRejection.Applies(url))
        {
            var bbc = BbcNewsSubmitRejection.Result();
            return StageOutcome.Rejected(bbc.RejectionMessage, bbc.ContentKind);
        }

        var normalisedUrls = allUrls.Select(StagedSubmissionUrlNormaliser.Normalise).Distinct().ToArray();
        // #2339: a full curator's own submit wins over an item already waiting for the link, so it does not stop them.
        var curatorSubmit = source == StagedSubmissionSource.Website && !submitter.Supervised &&
                            submitter.Permission == FullCuratorPermission;
        var (existing, superseded) = await LookForActive(normalisedUrls, submitter, curatorSubmit, cancellationToken);

        // A preview looks past an existing item or a stored link, so it can still say what the link is.
        if (existing != null && trace != null)
        {
            trace.Existing = existing;
        }
        else if (existing != null)
        {
            await KeepOnExisting(existing.Id, submitter, submitOptions, cancellationToken);
            return OutcomeFor(existing, submitter);
        }

        // A promote only ever creates a pending item (#2019), so it stops at anything the catalogue already stores.
        var promoting = source == StagedSubmissionSource.SignedOutQueue;
        var stageOnly = promoting || submitOptions.StageOnly;
        if (stageOnly)
        {
            // A promote, its preview and a stage-only pick write nothing to the catalogue, so lookups must not repair
            // stored rows.
            indexingContext = indexingContext with { SaveNothing = true };
        }

        if (stageOnly && await IsAnyStored(submitOptions.StageOnly ? allUrls : [url], cancellationToken))
        {
            if (trace == null)
            {
                return new StageOutcome(StageOutcomeKind.AlreadyInCatalogue);
            }

            trace.Stored = true;
        }

        // Route and categorise once for an owner-routed submit (#1697). Only that submit takes its podcast from the
        // owner route, so only that case passes the route on; every other submit routes and categorises in the submitter.
        var ownerRouted = IsOwnerRouted(submitOptions);
        EpisodeUrlRoute route;
        CategorisedItem categorised;
        try
        {
            route = await episodeUrlRouter.RouteByOwner(url, indexingContext);
            categorised = await urlCategoriser.Categorise(
                ownerRouted ? route.Podcast : null,
                url,
                indexingContext,
                submitOptions.MatchOtherServices,
                submitOptions.PrefetchedMeta,
                forceMetaExtract: submitOptions.RefreshMeta);
        }
        // A promoted link nobody can ever resolve is an answer, not a failure (#2066). Anything that might pass
        // on a retry is left to fail.
        catch (Exception ex) when (promoting && (ex is IUnresolvableLink ||
                                   ex is EpisodeNotFoundException && SpotifyPodcastServiceMatcher.IsMatch(url)))
        {
            return StageOutcome.Rejected(ex is IUnresolvableLink link
                ? link.UserMessage
                : "Spotify has no episode at this link. It may have been removed.");
        }

        if (trace != null)
        {
            trace.Route = route;
            trace.Categorised = categorised;
        }

        var precomputed = ownerRouted
            ? new SubmitPrecomputed(
                url,
                indexingContext,
                submitOptions.MatchOtherServices,
                submitOptions.PrefetchedMeta,
                submitOptions.RefreshMeta,
                route,
                categorised)
            : null;
        if (stageOnly && categorised.MatchingEpisode != null && trace == null)
        {
            // Before the gates: a language hold would otherwise stage an episode that is already stored.
            return new StageOutcome(StageOutcomeKind.AlreadyInCatalogue);
        }

        var signals = SubmitContentClassifier.FromSubmission(url, categorised);
        var resolved = categorised.ResolvedNonPodcastServiceItem;

        var publisherMatches = await PublisherMatchesNewsOrganisation(resolved?.Publisher, cancellationToken);
        var evidence = new SubmitParentEvidence(
            OwnerPodcast: route.Podcast,
            OwnerParent: route.Parent,
            ScrapedShowName: resolved?.ShowName,
            Publisher: resolved?.Publisher,
            StreamingService: resolved?.StreamingService,
            OwnerTitle: route.Owner?.Ids.YouTubeChannelTitle);

        var guess = SubmitContentClassifier.Guess(
            new SubmitGuessEvidence(signals, OwnerKind(url, route), publisherMatches));
        if (guess.Reject)
        {
            return StageOutcome.Rejected(guess.RejectionMessage);
        }

        var proposedParent = SubmitProposedParentResolver.Propose(
            guess,
            await WithNameMatches(evidence, guess, cancellationToken));

        var planned = await urlSubmitter.Submit(
            url,
            indexingContext,
            submitOptions with { PlanOnly = true, Precomputed = precomputed });
        if (trace != null)
        {
            trace.Planned = planned;
        }

        if (planned.Rejected)
        {
            return StageOutcome.Rejected(planned.RejectionMessage);
        }

        var hasPlan = planned.Plan is { IsEmpty: false };
        var hasGateHold = planned.LanguageHold != null || planned.IdentityHold != null;
        if (mayNotPersist && planned.RequiresCurator)
        {
            return StageOutcome.Rejected(SupervisedNeedsCuratorMessage);
        }

        if (promoting || mayNotPersist)
        {
            // An enrich has a plan but changes a stored item, so the result state decides, not the plan.
            var stored = planned;
            if (planned.LanguageHold != null)
            {
                // A TV show or news parent gates the language before it matches its stored items, so look again without
                // the gate (still plan-only) to see whether the link matches one on another platform.
                stored = await urlSubmitter.Submit(
                    url,
                    indexingContext,
                    submitOptions with { PlanOnly = true, Precomputed = precomputed, EnforceLanguageGate = false });
            }

            if (stored.EpisodeResult is SubmitResultState.Enriched or SubmitResultState.EpisodeAlreadyExists
                || stored.PodcastResult == SubmitResultState.PodcastRemoved)
            {
                return stageOnly
                    ? new StageOutcome(StageOutcomeKind.AlreadyInCatalogue)
                    : StageOutcome.Rejected(SupervisedNotStagedMessage);
            }

            // No new item and no question to answer (a swallowed lookup error, or one that needs a curator): never
            // reported as in the catalogue, so the queue row is kept.
            if (!hasGateHold && (!hasPlan || planned.EpisodeResult != SubmitResultState.Created))
            {
                if (promoting)
                {
                    return StageOutcome.Rejected(NothingToStageMessage);
                }

                if (!hasPlan)
                {
                    return StageOutcome.Rejected(SupervisedNotStagedMessage);
                }
            }
        }
        else if (!hasPlan && !hasGateHold)
        {
            // Enrich, already-exists or removed: no plan, so the persisting submit runs as today.
            var immediate = await urlSubmitter.Submit(
                url,
                indexingContext,
                submitOptions with { PlanOnly = false, Precomputed = precomputed });
            if (curatorSubmit && (immediate.Episode != null || immediate.PlayableId != null))
            {
                await SupersedeWaiting(url, submitter.Subject, cancellationToken);
            }

            return StageOutcome.Immediate(immediate);
        }

        var submission = new StagedSubmission
        {
            Id = Guid.NewGuid(),
            State = StagedSubmissionState.Staged,
            Source = source,
            SubmittedUrl = url,
            NormalisedUrls = normalisedUrls,
            DiscoveryResultId = discoveryResultId,
            Submitter = submitter,
            Scraped = BuildScraped(planned, signals.MadeAsFilm),
            Guess = ToGuess(guess),
            ProposedParent = proposedParent is null ? null : ToParent(proposedParent),
            Owner = ToOwner(route.Owner),
            SupervisorCreates = submitOptions.StageOnly ? true : null,
            SubmitterNotes = submitOptions.StageOnly ? submitOptions.SubmitterNotes : null
        };
        if (submitOptions.KeepAsPodcast && submission.Guess.Kind == ContentKind.Episode)
        {
            submission.Choices = new StagedSubmissionChoices { KeepAsPodcast = true };
        }
        if (trace != null)
        {
            // A preview stops here: everything a promote decides is decided, and nothing has been written.
            trace.WouldStage = submission;
            return StageOutcome.Staged(submission.Id, submission.Guess);
        }

        // Atomic against a concurrent stage of the same link (#1698): claim every normalised URL with a conditional
        // create, then look again. A call that lost the claim, or finds an active item now, returns that item.
        if (!await claimStore.TryClaim(normalisedUrls, submission.Id, cancellationToken))
        {
            var outcome = await ExistingOrBusy(normalisedUrls, submitter, cancellationToken);
            if (outcome.StagedSubmissionId is { } winnerId)
            {
                await KeepOnExisting(winnerId, submitter, submitOptions, cancellationToken);
            }

            return stageOnly && outcome.Kind == StageOutcomeKind.Rejected
                ? new StageOutcome(StageOutcomeKind.Busy, RejectionMessage: outcome.RejectionMessage)
                : outcome;
        }

        try
        {
            var (raced, waiting) = await LookForActive(normalisedUrls, submitter, curatorSubmit, cancellationToken);
            if (raced != null)
            {
                await KeepOnExisting(raced.Id, submitter, submitOptions, cancellationToken);
                return OutcomeFor(raced, submitter);
            }

            // The items this one replaces may hold other platforms' links and the submitter's notes (#2339): carry
            // them, submitted URL first, so the commit attaches every link.
            var replaced = superseded.Concat(waiting).DistinctBy(x => x.Id).ToArray();
            submission.NormalisedUrls = normalisedUrls.Concat(replaced.SelectMany(x => x.NormalisedUrls)).Distinct()
                .ToArray();
            submission.SubmitterNotes ??= replaced.Select(x => x.SubmitterNotes).FirstOrDefault(x => x != null);

            // Saved first, so a failure never loses a waiting item.
            await repository.Save(submission);
            await Close(replaced, submitter.Subject, x => IsSupersededBy(x, submitter.Subject), cancellationToken);
            return StageOutcome.Staged(submission.Id, submission.Guess);
        }
        finally
        {
            // The claim is a lease around "look, then save", so it is released on every exit (best effort, never
            // throws). After a successful save that is safe: the staged document is saved before the release, so a
            // call that wins the claim afterwards finds it in its re-look, and a discard then re-stage is not
            // refused for the rest of the lease.
            await claimStore.Release(normalisedUrls, submission.Id, cancellationToken);
        }
    }

    /// <summary>
    /// "Keep as podcast" given for a link that is already staged is saved on that item (#2284). As with
    /// <see cref="StagedSubmissionChoicesService"/>, a supervised submitter's item is left to its supervisors, and a
    /// supervised submitter's answer goes only on an item it creates. A failure is logged and leaves the accept as it was.
    /// </summary>
    private async Task KeepOnExisting(
        Guid id,
        StagedSubmissionSubmitter submitter,
        SubmitOptions submitOptions,
        CancellationToken cancellationToken)
    {
        if (!submitOptions.KeepAsPodcast || submitter.Supervised)
        {
            return;
        }

        try
        {
            for (var attempt = 0; attempt < KeepAttempts; attempt++)
            {
                var current = await repository.GetById(id, cancellationToken);
                if (current is not
                    {
                        State: StagedSubmissionState.Staged or StagedSubmissionState.AwaitingSupervisorReview,
                        Guess.Kind: ContentKind.Episode,
                        Submitter.Supervised: false,
                        ETag: { } etag
                    } ||
                    current.SupervisorCreates == true)
                {
                    logger.LogWarning("Could not save 'Keep as podcast' on staged submission '{StagedSubmissionId}'.", id);
                    return;
                }

                current.Choices ??= new StagedSubmissionChoices();
                if (current.Choices.KeepAsPodcast)
                {
                    return;
                }

                current.Choices.KeepAsPodcast = true;
                if (await repository.TryReplace(current, etag, cancellationToken) != null)
                {
                    return;
                }
            }

            logger.LogWarning(
                "Could not save 'Keep as podcast' on staged submission '{StagedSubmissionId}': it kept changing.", id);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not save 'Keep as podcast' on staged submission '{StagedSubmissionId}'.", id);
        }
    }

    private async Task<bool> IsAnyStored(IReadOnlyList<Uri> urls, CancellationToken cancellationToken)
    {
        foreach (var candidate in urls)
        {
            if (await urlMembershipLookup.IsStored(candidate, cancellationToken))
            {
                return true;
            }
        }

        return false;
    }

    public Task<StagedSubmission?> Get(Guid id, CancellationToken cancellationToken = default) =>
        repository.GetById(id, cancellationToken);

    public async Task<IReadOnlyList<StagedSubmission>> List(
        StagedSubmissionState? state,
        string? submitterSubject,
        CancellationToken cancellationToken = default)
    {
        var items = new List<StagedSubmission>();
        var source = (submitterSubject, state) switch
        {
            (not null, _) => repository.GetBySubmitter(submitterSubject),
            (null, { } stateFilter) => repository.GetByState(stateFilter),
            _ => repository.GetAll()
        };
        await foreach (var item in source.WithCancellation(cancellationToken))
        {
            if (state is null || item.State == state)
            {
                items.Add(item);
            }
        }

        return items;
    }

    public async Task<DiscardOutcome> Discard(
        Guid id, string? reason, StagedSubmissionActor actor, CancellationToken cancellationToken = default)
    {
        var current = await repository.GetById(id, cancellationToken);
        if (current is null)
        {
            return DiscardOutcome.NotFound;
        }

        // A supervised submitter's stage-only pick is discarded by whoever may create it (#2253).
        var supervisorPick = current.SupervisorCreates == true;
        var supervises = supervisorPick && actor.IsSupervisor &&
                         StagedSubmissionCommitter.IsSupervisorAllowed(current, actor.Subject, actor.IsAdmin);
        if (string.IsNullOrWhiteSpace(actor.Subject) ||
            (!actor.IsCurator && !supervises &&
             !string.Equals(current.Submitter.Subject, actor.Subject, StringComparison.Ordinal)))
        {
            // Another submitter's item is invisible to a non-curator, as on GET.
            return DiscardOutcome.NotFound;
        }

        if (supervisorPick && !supervises)
        {
            return DiscardOutcome.NotPermitted;
        }

        if (!StagedSubmissionTtl.IsActive(current.State))
        {
            return DiscardOutcome.AlreadyFinished;
        }

        if (current.ETag is null)
        {
            return DiscardOutcome.Conflict;
        }

        current.State = StagedSubmissionState.Discarded;
        current.DiscardReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        current.DiscardedBy = actor.Subject;
        var etag = await repository.TryReplace(current, current.ETag, cancellationToken);
        return etag is null ? DiscardOutcome.Conflict : DiscardOutcome.Discarded;
    }

    /// <summary>
    /// True when the submitter will route this link by its channel owner: no explicit podcast id, name or parent
    /// target, and not a create-podcast submit. Mirrors the owner-routed branch of <c>UrlSubmitter</c> (#1697).
    /// </summary>
    private static bool IsOwnerRouted(SubmitOptions submitOptions) =>
        !submitOptions.CreatePodcast
        && submitOptions.PodcastId == null
        && string.IsNullOrWhiteSpace(submitOptions.PodcastName)
        && submitOptions.Parent == null;

    private async Task<StageOutcome> ExistingOrBusy(
        IReadOnlyCollection<string> normalisedUrls, StagedSubmissionSubmitter submitter, CancellationToken cancellationToken)
    {
        var existing = await FindActiveAny(normalisedUrls, cancellationToken);
        return existing != null
            ? OutcomeFor(existing, submitter)
            : StageOutcome.Rejected("This link is claimed by another staging request, or one that finished moments ago; try again in a minute or two.");
    }

    private const string FullCuratorPermission = "curate";

    private static bool IsWaiting(StagedSubmission item) =>
        item.State is StagedSubmissionState.Staged or StagedSubmissionState.AwaitingSupervisorReview;

    /// <summary>On the header path a curator's own unsupervised item is not replaced: it is returned to them.</summary>
    private static bool IsSupersededBy(StagedSubmission item, string curatorSubject) =>
        IsWaiting(item) &&
        (item.Submitter.Supervised ||
         !string.Equals(item.Submitter.Subject, curatorSubject, StringComparison.Ordinal));

    /// <summary>
    /// The active item that stops this stage, if any, and the waiting ones a full curator's submit replaces (#2339).
    /// Every active item is looked at, so a replaced one never hides one that blocks.
    /// </summary>
    private async Task<(StagedSubmission? Blocking, List<StagedSubmission> Superseded)> LookForActive(
        IReadOnlyCollection<string> normalisedUrls,
        StagedSubmissionSubmitter submitter,
        bool curatorSubmit,
        CancellationToken cancellationToken)
    {
        var superseded = new List<StagedSubmission>();
        if (!curatorSubmit)
        {
            return (await FindActiveAny(normalisedUrls, cancellationToken), superseded);
        }

        StagedSubmission? blocking = null;
        foreach (var candidate in normalisedUrls)
        {
            await foreach (var active in repository.GetActiveByNormalisedUrl(candidate, cancellationToken))
            {
                if (!IsSupersededBy(active, submitter.Subject))
                {
                    blocking ??= active;
                }
                else if (superseded.All(x => x.Id != active.Id))
                {
                    superseded.Add(active);
                }
            }
        }

        return (blocking, superseded);
    }

    public async Task SupersedeWaiting(Uri url, string curatorSubject, CancellationToken cancellationToken = default)
    {
        try
        {
            var waiting = new List<StagedSubmission>();
            await foreach (var active in repository.GetActiveByNormalisedUrl(
                               StagedSubmissionUrlNormaliser.Normalise(url), cancellationToken))
            {
                if (IsWaiting(active))
                {
                    waiting.Add(active);
                }
            }

            await Close(waiting, curatorSubject, IsWaiting, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(ex, "Looking for the waiting items a curator's submit supersedes failed.");
        }
    }

    /// <summary>
    /// Discards each item while it still matches, re-reading one that changed under it (a choices save, say). A
    /// failure is logged and never undoes the submit.
    /// </summary>
    private async Task Close(
        IEnumerable<StagedSubmission> items,
        string curatorSubject,
        Func<StagedSubmission, bool> stillReplaceable,
        CancellationToken cancellationToken)
    {
        foreach (var item in items)
        {
            try
            {
                var current = item;
                var closed = false;
                for (var attempt = 0; !closed && attempt < KeepAttempts; attempt++)
                {
                    if (attempt > 0)
                    {
                        current = await repository.GetById(item.Id, cancellationToken);
                    }

                    if (current is not { ETag: { } etag } || !stillReplaceable(current))
                    {
                        break;
                    }

                    current.State = StagedSubmissionState.Discarded;
                    current.DiscardReason = SupersededReason;
                    current.DiscardedBy = curatorSubject;
                    closed = await repository.TryReplace(current, etag, cancellationToken) is not null;
                }

                if (!closed)
                {
                    logger.LogWarning("Superseded staged item {StagedSubmissionId} changed and was not closed.", item.Id);
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Closing superseded staged item {StagedSubmissionId} failed.", item.Id);
            }
        }
    }

    private async Task<StagedSubmission?> FindActiveAny(
        IReadOnlyCollection<string> normalisedUrls, CancellationToken cancellationToken)
    {
        foreach (var candidate in normalisedUrls)
        {
            var found = await FindActive(candidate, cancellationToken);
            if (found != null)
            {
                return found;
            }
        }

        return null;
    }

    private static StageOutcome OutcomeFor(StagedSubmission existing, StagedSubmissionSubmitter submitter) =>
        string.Equals(existing.Submitter.Subject, submitter.Subject, StringComparison.Ordinal)
            ? StageOutcome.AlreadyStaged(existing.Id, existing.Guess)
            : StageOutcome.ByOther(existing.Id, existing.Guess);

    private async Task<StagedSubmission?> FindActive(string normalised, CancellationToken cancellationToken)
    {
        await foreach (var active in repository.GetActiveByNormalisedUrl(normalised, cancellationToken))
        {
            return active;
        }

        return null;
    }

    private async Task<bool> PublisherMatchesNewsOrganisation(string? publisher, CancellationToken cancellationToken) =>
        !string.IsNullOrWhiteSpace(publisher)
        && (await PublisherNameAttachLookup.FindByName(newsOrganisations, publisher, cancellationToken)).Count > 0;

    /// <summary>
    /// Fills the by-name lists for the guessed kind, only when no owner has already decided the parent (the resolver
    /// reads the owner first). The draft name is the one a new parent of that kind would get, so a parent that exists
    /// only by that name is proposed as Existing, not New.
    /// </summary>
    private async Task<SubmitParentEvidence> WithNameMatches(
        SubmitParentEvidence evidence,
        SubmitGuess guess,
        CancellationToken cancellationToken)
    {
        if (evidence.OwnerPodcast != null || evidence.OwnerParent != null)
        {
            return evidence;
        }

        var kind = guess.ContentKind switch
        {
            SubmitClassification.Episode => SubmitProposedParentKind.Podcast,
            SubmitClassification.TvShowEpisode => SubmitProposedParentKind.TvShow,
            SubmitClassification.NewsReport => SubmitProposedParentKind.NewsOrganisation,
            _ => (SubmitProposedParentKind?)null
        };
        if (kind is null || SubmitProposedParentResolver.DraftName(kind.Value, evidence) is not { } name)
        {
            return evidence;
        }

        return kind.Value switch
        {
            SubmitProposedParentKind.Podcast => evidence with
            {
                PodcastsByName = await PodcastNameAttachLookup.FindByName(podcasts, name, cancellationToken)
            },
            SubmitProposedParentKind.TvShow => evidence with
            {
                TvShowsByName = await PublisherNameAttachLookup.FindByName(tvShows, name, cancellationToken)
            },
            _ => evidence with
            {
                NewsOrganisationsByName = await PublisherNameAttachLookup.FindByName(newsOrganisations, name, cancellationToken)
            }
        };
    }

    private static SubmitGuessOwner OwnerKind(Uri url, EpisodeUrlRoute route)
    {
        if (route.Parent is { } parent)
        {
            return parent.Kind switch
            {
                CatalogueParentKind.TvShow => SubmitGuessOwner.TvShow,
                CatalogueParentKind.NewsOrganisation => SubmitGuessOwner.NewsOrganisation,
                _ => SubmitGuessOwner.NewsShow
            };
        }

        if (route.Podcast != null)
        {
            return SubmitGuessOwner.Podcast;
        }

        return EpisodeUrlRouter.IsPodcastPlatformUrl(url) ? SubmitGuessOwner.Unrecognised : SubmitGuessOwner.NotLooked;
    }

    private static StagedSubmissionScrapedItem BuildScraped(SubmitResult planned, bool madeAsFilm)
    {
        var scraped = new StagedSubmissionScrapedItem { MadeAsFilm = madeAsFilm };
        var playable = planned.Plan?.Writes
            .OfType<SubmitPlanSaveEpisode>()
            .Select(write => (RedditPodcastPoster.Models.Catalogue.Playable)write.Episode)
            .FirstOrDefault()
            ?? planned.Plan?.Writes.OfType<SubmitPlanSavePlayable>().Select(write => write.Playable).FirstOrDefault();
        if (playable != null)
        {
            scraped.Title = playable.Title;
            scraped.Description = playable.Description;
            scraped.Release = playable.ReleaseSort;
            scraped.Duration = playable.Length > TimeSpan.Zero ? playable.Length : null;
            scraped.Explicit = playable.Explicit;
        }

        if (planned.LanguageHold is { } languageHold)
        {
            scraped.Language = new StagedSubmissionLanguage
            {
                Detected = languageHold.Code,
                Hold = new StagedSubmissionLanguageHold
                {
                    Code = languageHold.Code,
                    Name = languageHold.Name,
                    Signals = languageHold.Signals
                        .Select(signal => new StagedSubmissionLanguageSignal
                        {
                            Field = signal.Field,
                            Label = signal.Label,
                            Excerpt = signal.Excerpt,
                            Reason = signal.Reason
                        })
                        .ToArray()
                }
            };
        }

        if (planned.IdentityHold is { } identityHold)
        {
            scraped.Identity = new StagedSubmissionIdentity
            {
                Target = identityHold.Target,
                Query = identityHold.Query,
                Candidates = identityHold.Candidates
                    .Select(candidate => new StagedSubmissionIdentityCandidate
                    {
                        Key = candidate.Key,
                        Title = candidate.Title,
                        Year = candidate.Year,
                        Kind = candidate.Kind,
                        Source = candidate.Source,
                        TmdbId = candidate.TmdbId,
                        TvdbId = candidate.TvdbId,
                        PageUrl = candidate.PageUrl,
                        ThumbnailUrl = candidate.ThumbnailUrl,
                        Description = candidate.Description
                    })
                    .ToArray()
            };
        }

        return scraped;
    }

    private static StagedSubmissionGuess ToGuess(SubmitGuess guess) => new()
    {
        Kind = ParseContentKind(guess.ContentKind),
        Confidence = guess.Confidence switch
        {
            SubmitGuessConfidence.Low => StagedSubmissionConfidence.Low,
            SubmitGuessConfidence.Medium => StagedSubmissionConfidence.Medium,
            _ => StagedSubmissionConfidence.High
        },
        Reasons = guess.Reasons.ToArray(),
        Alternatives = guess.Alternatives.Select(ParseContentKind).ToArray()
    };

    private static ContentKind ParseContentKind(string kind) => kind switch
    {
        SubmitClassification.TvShowEpisode => ContentKind.TvShowEpisode,
        SubmitClassification.Film => ContentKind.Film,
        SubmitClassification.NewsReport => ContentKind.NewsReport,
        _ => ContentKind.Episode
    };

    private static StagedSubmissionParent ToParent(SubmitProposedParent proposed) => new()
    {
        Mode = proposed.Mode switch
        {
            SubmitProposedParentMode.Existing => StagedSubmissionParentMode.Existing,
            SubmitProposedParentMode.New => StagedSubmissionParentMode.New,
            _ => StagedSubmissionParentMode.Ambiguous
        },
        Kind = proposed.Kind switch
        {
            SubmitProposedParentKind.Podcast => StagedSubmissionParentKind.Podcast,
            SubmitProposedParentKind.TvShow => StagedSubmissionParentKind.TvShow,
            SubmitProposedParentKind.NewsOrganisation => StagedSubmissionParentKind.NewsOrganisation,
            _ => StagedSubmissionParentKind.NewsShow
        },
        Id = proposed.Existing?.Id,
        Name = proposed.Existing?.Name ?? proposed.DraftName,
        Draft = proposed.Mode == SubmitProposedParentMode.New && proposed.DraftName is { } draftName
            ? new StagedSubmissionParentDraft { Name = draftName }
            : null,
        CandidateIds = proposed.Mode == SubmitProposedParentMode.Ambiguous
            ? proposed.Candidates.Select(candidate => candidate.Id).ToArray()
            : null
    };

    private static StagedSubmissionOwner? ToOwner(EpisodeUrlOwner? owner)
    {
        if (owner is null)
        {
            return null;
        }

        var ids = owner.Ids;
        if (ids.SpotifyShowId is null && ids.ApplePodcastId is null && ids.YouTubeChannelId is null)
        {
            return null;
        }

        return new StagedSubmissionOwner
        {
            SpotifyShowId = ids.SpotifyShowId,
            ApplePodcastId = ids.ApplePodcastId,
            YouTubeChannelId = ids.YouTubeChannelId,
            Title = ids.YouTubeChannelTitle
        };
    }
}
