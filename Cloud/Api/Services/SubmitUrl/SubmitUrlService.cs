using Api.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.EntitySearchIndexer.Extensions;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Languages;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.Search.Models;
using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Languages;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.UrlSubmission.Staging;
using RedditPodcastPoster.UrlSubmission.Submitters;
using Podcast = RedditPodcastPoster.Models.Podcasts.Podcast;

namespace Api.Services.SubmitUrl;

public class SubmitUrlService(
    IPodcastRepository repository,
    IUrlSubmitter urlSubmitter,
    IEpisodeSearchIndexerService episodeSearchIndexerService,
    ILookupRepository lookupRepository,
    ILogger<SubmitUrlService> logger,
    IPlayableSearchDocumentSwap playableSearch,
    ICatalogueSubmitD1Push d1Push,
    IOptions<SubmitContentTypesOptions>? submitContentTypes = null,
    IStagedSubmissionService? stagedSubmissions = null,
    IOptions<SubmitStagingOptions>? submitStaging = null) : ISubmitUrlService
{
    public async Task<SubmitUrlResult> SubmitAsync(
        SubmitUrlRequest submitUrlModel,
        CancellationToken cancellationToken)
    {
        try
        {
            logger.LogInformation(
                "{RunName}: Handling url-submission: url: '{Url}', podcast-id: '{PodcastId}', podcast-name: '{PodcastName}'.",
                nameof(SubmitAsync), submitUrlModel.Url, submitUrlModel.PodcastId, submitUrlModel.PodcastName);
            var parentTarget = submitUrlModel.GetParentTarget(out var parentError);
            if (parentError != null)
            {
                logger.LogWarning("{RunName}: Rejected submit of '{Url}': {Error}", nameof(SubmitAsync),
                    submitUrlModel.Url, parentError);
                return new SubmitUrlResult(SubmitUrlStatus.BadRequest, Message: parentError);
            }

            // G5 (#1211): a BBC News page is rejected with its message whatever else the request carries, so the
            // parent-target URL check and the podcast-name lookup below cannot pre-empt it with a generic 400 / 409.
            if (submitContentTypes?.Value is { Enabled: true } && BbcNewsSubmitRejection.Applies(submitUrlModel.Url))
            {
                logger.LogInformation("{RunName}: Rejected BBC News page submit '{Url}'.", nameof(SubmitAsync),
                    submitUrlModel.Url);
                return new SubmitUrlResult(SubmitUrlStatus.Rejected, BbcNewsSubmitRejection.Result());
            }

            if (parentTarget != null && !UrlSubmitter.CanFileUnderCatalogueParent(submitUrlModel.Url))
            {
                return new SubmitUrlResult(SubmitUrlStatus.BadRequest,
                    Message: "Only Spotify, YouTube, Apple Podcasts, or a recognised streaming service URL can be filed as a TvShowEpisode or NewsReport.");
            }

            if (parentTarget != null)
            {
                logger.LogInformation(
                    "{RunName}: Filing '{Url}' under {Kind} '{ParentId}' ('{ParentName}').",
                    nameof(SubmitAsync), submitUrlModel.Url, parentTarget.Kind, parentTarget.Id, parentTarget.Name);
            }

            Guid? podcastId = submitUrlModel.PodcastId;
            // Name-only: unique → attach by id; many → 409; none → leave id unset so ingest creates a series with PodcastName.
            if (podcastId == null && !string.IsNullOrWhiteSpace(submitUrlModel.PodcastName))
            {
                var matches = await PodcastNameAttachLookup.FindByName(
                    repository,
                    submitUrlModel.PodcastName,
                    cancellationToken);

                if (matches.Count > 1)
                {
                    logger.LogWarning(
                        "{RunName}: Podcast name '{PodcastName}' matches {Count} rows; refusing first-iterator attach. Ids: {Ids}.",
                        nameof(SubmitAsync),
                        submitUrlModel.PodcastName,
                        matches.Count,
                        string.Join(", ", matches.Select(x => x.Id)));
                    return new SubmitUrlResult(
                        SubmitUrlStatus.Conflict,
                        AmbiguousPodcasts: matches.Select(x => x.Id));
                }

                if (matches.Count == 1)
                {
                    podcastId = matches[0].Id;
                }
            }

            // #1813/#1864: StageRequested (the curator header, or forced by the handler for a non-curate caller) stages the submit when submitStaging is on.
            var staging = submitUrlModel.StageRequested && submitStaging?.Value is { Enabled: true } &&
                          stagedSubmissions != null;
            if (staging && submitUrlModel.StagingSubmitter == null)
            {
                // Flag on but nobody to attribute the staged item to: refused, never an immediate submit.
                logger.LogWarning("{RunName}: Refused staged submit of '{Url}': the caller has no subject.",
                    nameof(SubmitAsync), submitUrlModel.Url);
                return new SubmitUrlResult(SubmitUrlStatus.BadRequest,
                    Message: "Staging a submit needs the submitting caller's subject.");
            }

            var supported = await SupportedLanguageCodes();
            var choice = CatalogueLanguageChoices.Parse(submitUrlModel.LanguageDecision);
            var identityChoice = CatalogueIdentityChoices.Parse(submitUrlModel.IdentityDecision);
            if (staging && (choice == CatalogueLanguageChoice.Cancel || identityChoice == CatalogueIdentityChoice.Cancel))
            {
                logger.LogInformation("{RunName}: Staged submit of '{Url}' answered cancel: nothing staged.",
                    nameof(SubmitAsync), submitUrlModel.Url);
                return new SubmitUrlResult(SubmitUrlStatus.Cancelled,
                    new SubmitResult(SubmitResultState.None, SubmitResultState.None));
            }

            if (staging)
            {
                // The language, identity and service-link answers are given when the staged item is committed, so a
                // header-on request carrying them does not apply them at stage time (#1813).
                choice = CatalogueLanguageChoice.Unset;
                identityChoice = CatalogueIdentityChoices.Parse(null);
            }

            var serviceLinkConflictChoice = ServiceLinkConflictChoice.CreateNew;
            Guid? serviceLinkConflictEpisodeId = null;
            if (submitUrlModel.CanResolveServiceLinkConflict)
            {
                if (!ServiceLinkConflictChoices.TryParseAnswer(
                        submitUrlModel.ServiceLinkConflictDecision,
                        out serviceLinkConflictChoice))
                {
                    return new SubmitUrlResult(SubmitUrlStatus.BadRequest,
                        Message: "serviceLinkConflictDecision must be 'overwrite', 'create-new' or 'cancel'.");
                }

                serviceLinkConflictEpisodeId = submitUrlModel.ServiceLinkConflictEpisodeId;
                if (serviceLinkConflictChoice == ServiceLinkConflictChoice.Cancel)
                {
                    // #1483: the curator cancelled a service-link conflict prompt. Nothing is submitted, so no path
                    // (podcast, catalogue kind or catalogue parent) can write; the submitter keeps its own early
                    // returns as a backstop.
                    logger.LogInformation(
                        "{RunName}: Service-link conflict answered cancel for '{Url}': nothing submitted.",
                        nameof(SubmitAsync), submitUrlModel.Url);
                    return new SubmitUrlResult(SubmitUrlStatus.Cancelled,
                        new SubmitResult(SubmitResultState.None, SubmitResultState.None));
                }
            }
            else if (!string.IsNullOrWhiteSpace(submitUrlModel.ServiceLinkConflictDecision) ||
                     submitUrlModel.ServiceLinkConflictEpisodeId != null)
            {
                logger.LogWarning(
                    "{RunName}: Ignoring serviceLinkConflictDecision '{Decision}' from a caller without the curate scope; a service-link conflict creates a new episode.",
                    nameof(SubmitAsync), submitUrlModel.ServiceLinkConflictDecision);
            }

            if (staging)
            {
                serviceLinkConflictChoice = ServiceLinkConflictChoice.CreateNew;
                serviceLinkConflictEpisodeId = null;
            }

            var submitOptions = new SubmitOptions(
                podcastId,
                true,
                PodcastName: submitUrlModel.PodcastName,
                PrefetchedMeta: submitUrlModel.PrefetchedMeta,
                Parent: parentTarget,
                EnforceLanguageGate: true,
                SupportedLanguageCodes: supported,
                LanguageChoice: choice,
                IdentityChoice: identityChoice,
                SelectedIdentityKey: staging ? null : submitUrlModel.SelectedIdentityKey,
                // A curator is asked before a conflicting episode is created or overwritten (#1416).
                ServiceLinkConflict: serviceLinkConflictChoice,
                ServiceLinkConflictEpisodeId: serviceLinkConflictEpisodeId);
            var indexingContext = new IndexingContext
            {
                SkipPodcastDiscovery = false,
                SkipExpensiveYouTubeQueries = false,
                SkipExpensiveSpotifyQueries = false
            };
            if (staging)
            {
                var outcome = await stagedSubmissions!.Stage(
                    submitUrlModel.Url,
                    submitUrlModel.StagingSubmitter!,
                    indexingContext,
                    submitOptions,
                    cancellationToken);
                return await ToStagedResult(
                    submitUrlModel, outcome, choice, identityChoice, serviceLinkConflictChoice, cancellationToken);
            }

            var result = await urlSubmitter.Submit(submitUrlModel.Url, indexingContext, submitOptions);
            var completed = await CompleteSubmit(
                submitUrlModel, result, choice, identityChoice, serviceLinkConflictChoice, cancellationToken);
            if (completed.Status == SubmitUrlStatus.Ok && (result.Episode != null || result.PlayableId != null) &&
                submitUrlModel.SupersedingCurator is { } curatorSubject && stagedSubmissions != null)
            {
                await stagedSubmissions.SupersedeWaiting(submitUrlModel.Url, curatorSubject, cancellationToken);
            }

            return completed;
        }
        catch (AmbiguousPodcastNameException ex)
        {
            logger.LogWarning(
                ex,
                "{RunName}: Ambiguous podcast name '{PodcastName}' on submit of '{Url}'.",
                nameof(SubmitAsync),
                ex.PodcastName,
                submitUrlModel.Url);
            return new SubmitUrlResult(SubmitUrlStatus.Conflict, AmbiguousPodcasts: ex.PodcastIds);
        }
        catch (AmbiguousParentNameException ex)
        {
            logger.LogWarning(
                ex,
                "{RunName}: Ambiguous {ContentKind} parent '{ParentName}' on submit of '{Url}'.",
                nameof(SubmitAsync),
                ex.ContentKind,
                ex.ParentName,
                submitUrlModel.Url);
            return new SubmitUrlResult(
                SubmitUrlStatus.Conflict,
                AmbiguousPodcasts: ex.ParentIds,
                ContentKind: ex.ContentKind,
                ParentName: ex.ParentName);
        }
        catch (SubmitParentNotFoundException ex)
        {
            logger.LogWarning(
                ex,
                "{RunName}: Submit referenced missing {Kind} id '{ParentId}' for '{Url}'.",
                nameof(SubmitAsync),
                ex.Kind,
                ex.ParentId,
                submitUrlModel.Url);
            return new SubmitUrlResult(SubmitUrlStatus.ParentNotFound, Message: $"{ex.Kind} not found");
        }
        catch (SubmitPodcastNotFoundException ex)
        {
            logger.LogWarning(
                ex,
                "{RunName}: Submit referenced missing podcast id '{PodcastId}' for '{Url}'.",
                nameof(SubmitAsync),
                ex.PodcastId,
                submitUrlModel.Url);
            return new SubmitUrlResult(SubmitUrlStatus.PodcastNotFound, Message: "Podcast not found");
        }
        catch (CatalogueLanguageRegistrationException ex)
        {
            logger.LogWarning(
                ex,
                "{RunName}: Submit of '{Url}' could not add the supported language. {Message}",
                nameof(SubmitAsync),
                submitUrlModel.Url,
                ex.Message);
            return new SubmitUrlResult(SubmitUrlStatus.BadRequest, Message: ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            logger.LogWarning(
                ex,
                "{RunName}: Submit of '{Url}' could not be stored. {Message}",
                nameof(SubmitAsync),
                submitUrlModel.Url,
                ex.Message);
            return new SubmitUrlResult(SubmitUrlStatus.Failed, Message: ex.Message);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "{RunName}: Failed to submit url '{Url}'.", nameof(SubmitAsync), submitUrlModel.Url);
            return new SubmitUrlResult(SubmitUrlStatus.Failed, Message: "Failure");
        }
    }

    /// <summary>
    /// Maps a stage outcome (#1813). A staged, already-staged or other-subject item is the staged result (a submit-only
    /// caller cannot read another subject's item, so it is told the link is awaiting review and given no id); an
    /// immediate outcome runs the identical post-submit tail as the flag-off submit; a rejection answers as the
    /// flag-off rejection does.
    /// </summary>
    private async Task<SubmitUrlResult> ToStagedResult(
        SubmitUrlRequest submitUrlModel,
        StageOutcome outcome,
        CatalogueLanguageChoice choice,
        CatalogueIdentityChoice identityChoice,
        ServiceLinkConflictChoice serviceLinkConflictChoice,
        CancellationToken cancellationToken)
    {
        switch (outcome.Kind)
        {
            case StageOutcomeKind.Immediate when outcome.ImmediateResult is { } immediate:
                return await CompleteSubmit(
                    submitUrlModel, immediate, choice, identityChoice, serviceLinkConflictChoice, cancellationToken);
            case StageOutcomeKind.Staged or StageOutcomeKind.AlreadyStaged or StageOutcomeKind.StagedByOther
                when outcome.StagedSubmissionId == null || outcome.Guess == null:
                logger.LogError(
                    "{RunName}: Stage outcome {Kind} for '{Url}' carries no staged id or guess.",
                    nameof(SubmitAsync), outcome.Kind, submitUrlModel.Url);
                return new SubmitUrlResult(SubmitUrlStatus.Failed, Message: "Failure");
            case StageOutcomeKind.StagedByOther
                when !string.Equals(submitUrlModel.StagingSubmitter?.Permission, "curate", StringComparison.Ordinal):
                return new SubmitUrlResult(SubmitUrlStatus.AlreadyAwaitingReview,
                    Message: "This link is already awaiting review.");
            case StageOutcomeKind.Staged or StageOutcomeKind.AlreadyStaged or StageOutcomeKind.StagedByOther:
                return new SubmitUrlResult(SubmitUrlStatus.Staged, Staged: outcome);
            default:
                return new SubmitUrlResult(
                    SubmitUrlStatus.Rejected,
                    new SubmitResult(
                        SubmitResultState.None,
                        SubmitResultState.None,
                        ContentKind: outcome.RejectionContentKind,
                        Rejected: true,
                        RejectionMessage: outcome.RejectionMessage));
        }
    }

    /// <summary>
    /// What follows a persisting submit: refusals, decision holds, search indexing and the status. Shared by the
    /// immediate submit and a stage outcome that ran immediately, so the two answer identically.
    /// </summary>
    private async Task<SubmitUrlResult> CompleteSubmit(
        SubmitUrlRequest submitUrlModel,
        SubmitResult result,
        CatalogueLanguageChoice choice,
        CatalogueIdentityChoice identityChoice,
        ServiceLinkConflictChoice serviceLinkConflictChoice,
        CancellationToken cancellationToken)
    {
        if (result.NameRedirectRefusal is { } redirectRefusal)
        {
            return new SubmitUrlResult(
                redirectRefusal.IsRetryable
                    ? SubmitUrlStatus.RedirectCheckUnavailable
                    : SubmitUrlStatus.RedirectConflict,
                result,
                redirectRefusal.Message);
        }

        if (result.FilmNameConflict is { } nameConflict)
        {
            return new SubmitUrlResult(SubmitUrlStatus.FilmNameConflict, result, nameConflict.Message);
        }

        if (result.Rejected)
        {
            return new SubmitUrlResult(SubmitUrlStatus.Rejected, result);
        }

        if (result.RequiresCurator)
        {
            return new SubmitUrlResult(SubmitUrlStatus.RequiresCurator, result);
        }

        if (choice == CatalogueLanguageChoice.Cancel || identityChoice == CatalogueIdentityChoice.Cancel ||
            serviceLinkConflictChoice == ServiceLinkConflictChoice.Cancel)
        {
            return new SubmitUrlResult(SubmitUrlStatus.Cancelled, result);
        }

        if (result.LanguageHold is { Code: { Length: > 0 } })
        {
            return new SubmitUrlResult(SubmitUrlStatus.LanguageDecisionRequired, result);
        }

        if (result.IdentityHold is { Candidates.Count: > 0 })
        {
            return new SubmitUrlResult(SubmitUrlStatus.IdentityDecisionRequired, result);
        }

        if (result.ServiceLinkConflict != null)
        {
            return new SubmitUrlResult(SubmitUrlStatus.ServiceLinkConflictDecisionRequired, result);
        }

        var episodeId = result.Episode?.Id;
        if (result.CatalogueSearchSource is { } searchSource)
        {
            await IndexCatalogueParentItem(searchSource, cancellationToken);
        }

        if (result.FilmSearchSource is { } film)
        {
            await CatalogueSubmitSearchIndexing.IndexFilmAsync(playableSearch, film, logger, cancellationToken);
            await d1Push.FilmAsync(film);
        }

        if (result.PlayableId.HasValue && result.Episode == null)
        {
            return new SubmitUrlResult(SubmitUrlStatus.Ok, result);
        }

        if (result.SplitOffEpisode is { } splitOff)
        {
            // #1484: the overwritten episode and its split-off in one indexing call. The split-off is hidden
            // (removed) until a curator approves it, so indexing it keeps it out of search.
            await IndexEpisodes(
                episodeId.HasValue ? [episodeId.Value, splitOff.Id] : [splitOff.Id], cancellationToken);
        }
        else if (result.EpisodeResult is SubmitResultState.Created or SubmitResultState.Enriched)
        {
            if (episodeId.HasValue)
            {
                await IndexEpisode(episodeId.Value, cancellationToken);
            }
            else
            {
                logger.LogError(
                    "Submit result indicated episode state '{EpisodeResult}' but no episode id was returned. Url: '{Url}'.",
                    result.EpisodeResult,
                    submitUrlModel.Url);
            }
        }

        return new SubmitUrlResult(SubmitUrlStatus.Ok, result);
    }

    private async Task IndexEpisode(Guid episodeId, CancellationToken cancellationToken)
    {
        try
        {
            await episodeSearchIndexerService.IndexEpisode(episodeId, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to index episode after submission. EpisodeId: '{EpisodeId}'.", episodeId);
        }
    }

    private async Task IndexEpisodes(Guid[] episodeIds, CancellationToken cancellationToken)
    {
        try
        {
            await episodeSearchIndexerService.IndexEpisodes(episodeIds, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to index episodes after submission. EpisodeIds: '{EpisodeIds}'.",
                string.Join(", ", episodeIds));
        }
    }

    /// <summary>A URL routed to a news organisation / TV show is indexed now, like a podcast episode.</summary>
    private async Task IndexCatalogueParentItem(CatalogueSearchSource source, CancellationToken cancellationToken)
    {
        await CatalogueSubmitSearchIndexing.IndexAsync(playableSearch, source, logger, cancellationToken);
        await d1Push.PlayableAsync(source);
    }

    private Task<IReadOnlyCollection<string>> SupportedLanguageCodes() =>
        SupportedLanguageCodeSource.Load(lookupRepository);
}
