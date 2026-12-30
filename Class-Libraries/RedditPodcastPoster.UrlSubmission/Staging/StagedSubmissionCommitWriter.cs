using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.YouTube;
using RedditPodcastPoster.PodcastServices.Apple.Resolvers;
using RedditPodcastPoster.PodcastServices.Spotify.Resolvers;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.UrlSubmission.Languages;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Planning;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.UrlSubmission.Submitters;

namespace RedditPodcastPoster.UrlSubmission.Staging;

/// <summary>
/// Writes one staged commit (S7). A new TV show or news organisation parent is created through
/// <see cref="ICatalogueParentFromOwnerCreator"/> under its pre-allocated id (R2), then its child is filed under it.
/// Everything else is a submit plan (<see cref="SubmitOptions.PlanOnly"/>) whose ids are rewritten onto the
/// pre-allocated ids by <see cref="StagedSubmissionPlanIds"/> and committed by <see cref="SubmitPlanCommitter"/>.
/// A new parent of kind Podcast is the one plan route that creates a podcast; R2 never does.
/// </summary>
public sealed class StagedSubmissionCommitWriter(
    IUrlSubmitter urlSubmitter,
    ICatalogueParentFromOwnerCreator parentFromOwnerCreator,
    IPodcastRepository podcasts,
    IEpisodeRepository episodes,
    IFilmRepository films,
    ITvShowRepository tvShows,
    ITvShowEpisodeRepository tvShowEpisodes,
    INewsOrganisationRepository newsOrganisations,
    INewsReportRepository newsReports,
    IFileKeyAllocator fileKeyAllocator,
    ICatalogueIdentityEnricher identityEnricher,
    ILookupRepository lookupRepository) : IStagedSubmissionCommitWriter
{
    public async Task<StagedCommitWriteResult> Write(
        StagedCommitWriteRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var parentKind = request.Decision.ParentKind;
        // One read of the supported-language list serves the whole commit (the new parent and its child plan).
        var supported = await SupportedLanguageCodeSource.Load(lookupRepository);
        if (request.NewParent && parentKind is StagedSubmissionParentKind.TvShow or StagedSubmissionParentKind.NewsOrganisation)
        {
            return await WriteUnderNewCatalogueParent(request, supported, cancellationToken);
        }

        return await WritePlan(request, supported, cancellationToken);
    }

    /// <summary>R2: the owner's new TV show or news organisation first (stable id), then its child.</summary>
    private async Task<StagedCommitWriteResult> WriteUnderNewCatalogueParent(
        StagedCommitWriteRequest request,
        IReadOnlyCollection<string> supported,
        CancellationToken cancellationToken)
    {
        var parentKind = request.Decision.ParentKind == StagedSubmissionParentKind.TvShow
            ? CatalogueParentKind.TvShow
            : CatalogueParentKind.NewsOrganisation;
        var created = await parentFromOwnerCreator.Create(
            new CreateParentFromOwnerRequest(
                request.Url,
                parentKind,
                request.NewParentName,
                ParentId: request.ParentId,
                ChildTitle: request.ChildTitle,
                ChildDescription: request.ChildDescription),
            request.IndexingContext,
            new SubmitOptions(
                null,
                MatchOtherServices: true,
                LanguageChoice: CatalogueLanguageChoices.Parse(request.Decision.Language),
                EnforceLanguageGate: true,
                SupportedLanguageCodes: supported),
            cancellationToken);

        if (created.LanguageHold != null)
        {
            return StagedCommitWriteResult.Rejected("A language decision is still required for the new parent.");
        }

        if (created.RedirectRefusal is { } refusal)
        {
            // #1792: nothing was written (the guard runs before the parent's file key and save), so the lease reverts.
            return StagedCommitWriteResult.Rejected(refusal.Message);
        }

        if (!created.Succeeded)
        {
            var message = $"The new {parentKind} could not be created: {created.Outcome}.";
            return ClaimantOf(created) is { } claimant
                ? StagedCommitWriteResult.RejectedClaimedOwner(message, claimant.Id, claimant.Kind)
                : StagedCommitWriteResult.Rejected(message);
        }

        // The parent exists now (created, or an earlier attempt under the same id), so the child files under it.
        // Every failure from here on keeps the lease: the parent is already written.
        var child = await WritePlan(request with { NewParent = false }, supported, cancellationToken);
        return child.Outcome == StagedCommitWriteOutcome.Written
            ? StagedCommitWriteResult.Written(parentCreated: true)
            : child with { ParentCreated = true };
    }

    private async Task<StagedCommitWriteResult> WritePlan(
        StagedCommitWriteRequest request,
        IReadOnlyCollection<string> supported,
        CancellationToken cancellationToken)
    {
        var decision = request.Decision;
        var isEpisode = decision.Kind == ContentKind.Episode;
        var parentTarget = request.ParentId is { } parentId
            && !request.NewParent
            && decision.Kind != ContentKind.Film
            && decision.ParentKind != StagedSubmissionParentKind.Podcast
            ? new CatalogueParentTarget(ToCatalogueKind(decision.ParentKind!.Value), parentId)
            : null;

        var planned = await urlSubmitter.Submit(
            request.Url,
            request.IndexingContext,
            new SubmitOptions(
                PodcastId: isEpisode && !request.NewParent ? request.ParentId : null,
                MatchOtherServices: true,
                CreatePodcast: isEpisode && request.NewParent,
                Parent: parentTarget,
                EnforceLanguageGate: true,
                SupportedLanguageCodes: supported,
                LanguageChoice: CatalogueLanguageChoices.Parse(decision.Language),
                IdentityChoice: CatalogueIdentityChoices.Parse(decision.Identity),
                SelectedIdentityKey: decision.SelectedIdentityKey,
                PlanOnly: true,
                // The plan's film is renamed to the curator's title below, so that is the name to check.
                FilmTitle: decision.Kind == ContentKind.Film ? decision.Title : null));

        if (planned.Rejected)
        {
            return StagedCommitWriteResult.Rejected(planned.RejectionMessage);
        }

        if (planned.LanguageHold != null || planned.IdentityHold != null)
        {
            return StagedCommitWriteResult.Rejected("A language or identity decision is still required.");
        }

        if (planned.PodcastResult == SubmitResultState.PodcastRemoved)
        {
            return StagedCommitWriteResult.Rejected("The podcast is removed.");
        }

        if (planned.EpisodeResult is SubmitResultState.Enriched or SubmitResultState.EpisodeAlreadyExists)
        {
            // The URL already has a stored item the submit would enrich rather than create: a duplicate, not a new child.
            var existingId = planned.Episode?.Id ?? planned.PlayableId;
            return existingId is { } found
                ? StagedCommitWriteResult.Exists(found)
                : StagedCommitWriteResult.Rejected("The URL already exists in the catalogue.");
        }

        if (planned.Plan is not { IsEmpty: false } plan)
        {
            return StagedCommitWriteResult.Rejected("Nothing new to commit for this URL.");
        }

        var parentCreated = request.NewParent && plan.Writes.Any(write => write is SubmitPlanSavePodcast);
        var rewritten = StagedSubmissionPlanIds.Apply(plan, request);
        if (request.Choices is { } choices)
        {
            foreach (var save in rewritten.Writes.OfType<SubmitPlanSaveEpisode>()
                         .Where(x => x.Episode.Id == request.ChildId))
            {
                choices.ApplyTo(save.Episode);
            }
        }

        await NewCommitter().Commit(rewritten);
        return StagedCommitWriteResult.Written(parentCreated);
    }

    public async Task<StagedSubmissionCommitUrl> AttachUrl(
        StagedCommitWriteRequest request,
        Uri url,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(url);
        try
        {
            return await AttachOne(request, url);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return UrlResult(url, StagedSubmissionUrlOutcome.Failed, ex.Message);
        }
    }

    private async Task<StagedSubmissionCommitUrl> AttachOne(StagedCommitWriteRequest request, Uri url)
    {
        var decision = request.Decision;
        var isEpisode = decision.Kind == ContentKind.Episode;
        // The item exists now, so its parent is an existing one (a new parent was created before the child).
        var parentTarget = request.ParentId is { } parentId
            && decision.Kind != ContentKind.Film
            && decision.ParentKind != StagedSubmissionParentKind.Podcast
            ? new CatalogueParentTarget(ToCatalogueKind(decision.ParentKind!.Value), parentId)
            : null;

        // One plan-only submit decides everything, and the plan it returns is the only thing ever persisted: there is
        // no second match that could differ from this one, so nothing can be created or enriched other than the item.
        // EnrichOnly only constrains a TV show or news parent (it is the planner's own switch for those); a podcast
        // episode's constraint is the plan check below.
        var supported = await SupportedLanguageCodeSource.Load(lookupRepository);
        var planned = await urlSubmitter.Submit(
            url,
            request.IndexingContext,
            new SubmitOptions(
                PodcastId: isEpisode ? request.ParentId : null,
                MatchOtherServices: true,
                Parent: parentTarget,
                EnrichOnly: parentTarget != null,
                EnforceLanguageGate: true,
                SupportedLanguageCodes: supported,
                LanguageChoice: CatalogueLanguageChoices.Parse(decision.Language),
                IdentityChoice: CatalogueIdentityChoices.Parse(decision.Identity),
                SelectedIdentityKey: decision.SelectedIdentityKey,
                PlanOnly: true,
                // The committed film's own name: a URL that would plan a new film meets it and is NotMatched.
                FilmTitle: decision.Kind != ContentKind.Film ? null
                    : string.IsNullOrWhiteSpace(decision.Title) ? request.ChildTitle : decision.Title));
        if (planned.FilmNameConflict != null)
        {
            // An extra film URL that matches no stored link would be planned as a new film under a taken name.
            return UrlResult(url, StagedSubmissionUrlOutcome.NotMatched, "The URL matched no stored item to add it to.");
        }

        if (planned.Rejected || planned.LanguageHold != null || planned.IdentityHold != null)
        {
            return UrlResult(url, StagedSubmissionUrlOutcome.Failed,
                planned.RejectionMessage ?? "A language or identity decision is required for this URL.");
        }

        // No service-link conflict hold can arrive here: the hold exists only for the Prompt and Overwrite choices and
        // this submit uses the default CreateNew (#1823). A different stored service id is the matched-id check below.
        // The state decides first: only an enrich or an already-stored match can be this item. A Created or empty
        // result carries a fresh id of its own, which must never be read as another item's.
        if (planned.EpisodeResult is not (SubmitResultState.Enriched or SubmitResultState.EpisodeAlreadyExists))
        {
            return UrlResult(url, StagedSubmissionUrlOutcome.NotMatched, "The URL matched no stored item to add it to.");
        }

        var matchedId = planned.Episode?.Id ?? planned.PlayableId;
        if (matchedId is null)
        {
            return UrlResult(url, StagedSubmissionUrlOutcome.NotMatched, "The URL matched no stored item to add it to.");
        }

        if (matchedId != request.ChildId)
        {
            return UrlResult(url, StagedSubmissionUrlOutcome.Conflict, "The URL already belongs to a different item.");
        }

        if (planned.EpisodeResult == SubmitResultState.EpisodeAlreadyExists)
        {
            // The plan writes nothing, so the URL is stored on the item only when it is the one the item already holds.
            // A matched item (for example found by a Spotify title search) that holds a different id for the URL's
            // own service keeps that id, so the URL is not stored: report it rather than claim it was attached (#1828).
            return DifferentHeldServiceId(url, planned.Episode) is { } service
                ? UrlResult(url, StagedSubmissionUrlOutcome.Conflict,
                    $"The URL carries a different {service} id than this item holds.")
                : UrlResult(url, StagedSubmissionUrlOutcome.Attached);
        }

        if (planned.Plan is not { IsEmpty: false } plan || !WritesOnlyThisItem(plan, request))
        {
            return UrlResult(url, StagedSubmissionUrlOutcome.NotMatched,
                "Adding the URL would write something other than this item, so nothing was written.");
        }

        await NewCommitter().Commit(plan);
        return UrlResult(url, StagedSubmissionUrlOutcome.Attached);
    }

    /// <summary>
    /// The service name when <paramref name="url"/> is a Spotify, Apple or YouTube episode URL whose id differs from the
    /// id the matched episode already holds for that service; null when the ids are equal, the episode holds none for
    /// that service yet, the URL carries no such id, or there is no matched episode to compare against.
    /// </summary>
    private static string? DifferentHeldServiceId(Uri url, Episode? stored)
    {
        if (stored is null)
        {
            return null;
        }

        // The id resolvers are pattern based and not host aware (an Apple URL can contain "episode/"), so each is only
        // consulted for its own service's host.
        var spotify = IsHost(url, "spotify.com") ? SpotifyIdResolver.GetEpisodeId(url) : null;
        if (!string.IsNullOrEmpty(spotify)
            && EpisodeServicePresence.SpotifyEpisodeId(stored) is { } heldSpotify
            && !string.Equals(spotify, heldSpotify, StringComparison.Ordinal))
        {
            return "Spotify";
        }

        if (IsHost(url, "apple.com") && AppleIdResolver.GetEpisodeId(url) is { } apple
            && EpisodeServicePresence.AppleEpisodeId(stored) is { } heldApple
            && apple != heldApple)
        {
            return "Apple";
        }

        if ((IsHost(url, "youtube.com") || IsHost(url, "youtu.be"))
            && YouTubeIdResolver.Extract(url) is { Length: > 0 } youTube
            && EpisodeServicePresence.YouTubeEpisodeId(stored) is { } heldYouTube
            && !string.Equals(youTube, heldYouTube, StringComparison.Ordinal))
        {
            return "YouTube";
        }

        return null;
    }

    private static bool IsHost(Uri url, string domain) =>
        url.Host.Equals(domain, StringComparison.OrdinalIgnoreCase)
        || url.Host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when every write of the plan is this item's own save (the child's episode or playable, plus the podcast
    /// it was filed under when the enrich also touched it). Anything else (a new item, another id, a new parent) is refused.
    /// </summary>
    private static bool WritesOnlyThisItem(SubmitPlan plan, StagedCommitWriteRequest request)
    {
        var ownsChild = false;
        foreach (var write in plan.Writes)
        {
            switch (write)
            {
                case SubmitPlanSaveEpisode save when save.Episode.Id == request.ChildId:
                case SubmitPlanSavePlayable playable when playable.Playable.Id == request.ChildId:
                    ownsChild = true;
                    break;
                case SubmitPlanSavePodcast podcast when request.Decision.Kind == ContentKind.Episode
                                                         && podcast.Podcast.Id == request.ParentId:
                    break;
                default:
                    return false;
            }
        }

        return ownsChild;
    }

    private static StagedSubmissionCommitUrl UrlResult(Uri url, StagedSubmissionUrlOutcome outcome, string? message = null) =>
        new() { Url = url.ToString(), Outcome = outcome, Message = message };

    private SubmitPlanCommitter NewCommitter() => new(
        podcasts: podcasts,
        episodes: episodes,
        films: films,
        tvShows: tvShows,
        tvShowEpisodes: tvShowEpisodes,
        newsOrganisations: newsOrganisations,
        newsReports: newsReports,
        fileKeyAllocator: fileKeyAllocator,
        identityEnricher: identityEnricher);

    /// <summary>The single podcast or parent holding a claimed owner (#1861); none when it is ambiguous or not a claim.</summary>
    private static (Guid Id, StagedSubmissionClaimantKind Kind)? ClaimantOf(CreateParentFromOwnerResult created) =>
        created.Outcome switch
        {
            CreateParentFromOwnerOutcome.PodcastOwnsOwner when created.ConflictPodcastIds is { Count: 1 } ids
                => (ids[0], StagedSubmissionClaimantKind.Podcast),
            CreateParentFromOwnerOutcome.PodcastOwnsOwner when created.ConflictPodcastId is { } id
                => (id, StagedSubmissionClaimantKind.Podcast),
            CreateParentFromOwnerOutcome.ParentOwnsOwner when created.ConflictParentIds is { Count: 1 } ids
                && created.ConflictParentKind is { } kind
                => (ids[0], kind switch
                {
                    CatalogueParentKind.TvShow => StagedSubmissionClaimantKind.TvShow,
                    CatalogueParentKind.NewsOrganisation => StagedSubmissionClaimantKind.NewsOrganisation,
                    _ => StagedSubmissionClaimantKind.NewsShow
                }),
            _ => null
        };

    private static CatalogueParentKind ToCatalogueKind(StagedSubmissionParentKind kind) => kind switch
    {
        StagedSubmissionParentKind.TvShow => CatalogueParentKind.TvShow,
        StagedSubmissionParentKind.NewsOrganisation => CatalogueParentKind.NewsOrganisation,
        _ => CatalogueParentKind.NewsShow
    };
}
