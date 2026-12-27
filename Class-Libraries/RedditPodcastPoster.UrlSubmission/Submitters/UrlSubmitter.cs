using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Processors;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;

namespace RedditPodcastPoster.UrlSubmission.Submitters;

public class UrlSubmitter(
    IPodcastRepository podcastRepository,
    IUrlCategoriser urlCategoriser,
    ICategorisedItemProcessor categorisedItemProcessor,
    ILogger<UrlSubmitter> logger,
    ICatalogueParentLookup catalogueParentLookup,
    ICatalogueParentSubmitter catalogueParentSubmitter,
    IEpisodeUrlRouter episodeUrlRouter,
    ICatalogueOwnershipGuard catalogueOwnershipGuard,
    IOptions<SubmitContentTypesOptions>? submitContentTypes = null)
    : IUrlSubmitter
{
    public async Task<SubmitResult> Submit(
        Uri url,
        IndexingContext indexingContext,
        SubmitOptions submitOptions)
    {
        var episodeResult = SubmitResultState.None;
        try
        {
            if (submitContentTypes?.Value is { Enabled: true } && BbcNewsSubmitRejection.Applies(url))
            {
                // G5 (#1211): BBC news comes in only via iPlayer or the BBC News YouTube channel. Reject before
                // any categorise or persist, so nothing is saved under BBC News.
                logger.LogInformation("Rejected BBC News page submit '{Url}'.", url);
                return BbcNewsSubmitRejection.Result();
            }

            // An item moved out of a podcast (to a film, film trailer, TV episode or news report) keeps its
            // YouTube / Spotify / Apple URL there, and its episode row is gone. Re-submitting that URL must not
            // re-create the podcast episode (#1089). Same ownership rule as the indexer and discovery.
            var catalogueOwner = await SlowStepTimer.Run(logger, "catalogue-owner-check",
                () => catalogueOwnershipGuard.FindOwner(url, CancellationToken.None));
            if (catalogueOwner is { AlwaysStopsSubmit: true })
            {
                // Films and trailers (film or TV show) have no podcast-platform resubmit path, so such an owner always stops here.
                return CatalogueOwned(url, catalogueOwner);
            }

            if (submitOptions.Parent is { } target)
            {
                return await SubmitToParentTarget(target, url, indexingContext, submitOptions, catalogueOwner);
            }

            Podcast? podcast = null;
            CatalogueParentMatch? parent = null;
            EpisodeUrlOwner? owner = null;
            var ownerRouted = false;
            CategorisedItem? precomputedCategorised = null;
            var routesToParents = IsPodcastPlatformUrl(url);
            if (!submitOptions.CreatePodcast)
            {
                if (submitOptions.PodcastId != null)
                {
                    podcast = await SlowStepTimer.Run(logger, "podcast-lookup",
                        () => podcastRepository.GetPodcast(submitOptions.PodcastId.Value));
                    if (podcast == null && routesToParents)
                    {
                        parent = await SlowStepTimer.Run(logger, "parent-lookup",
                            () => catalogueParentLookup.FindById(submitOptions.PodcastId.Value));
                    }

                    if (podcast == null && parent == null)
                    {
                        logger.LogWarning(
                            "Submit referenced podcast id '{PodcastId}' which does not exist.",
                            submitOptions.PodcastId.Value);
                        throw new SubmitPodcastNotFoundException(submitOptions.PodcastId.Value);
                    }
                }
                else if (!string.IsNullOrWhiteSpace(submitOptions.PodcastName))
                {
                    var matches = await SlowStepTimer.Run(logger, "podcast-lookup",
                        () => PodcastNameAttachLookup.FindByName(podcastRepository, submitOptions.PodcastName));
                    if (matches.Count > 1)
                    {
                        logger.LogWarning(
                            "Podcast name '{PodcastName}' matches {Count} rows; refusing first-iterator attach. Ids: {Ids}.",
                            submitOptions.PodcastName,
                            matches.Count,
                            string.Join(", ", matches.Select(x => x.Id)));
                        throw new AmbiguousPodcastNameException(
                            submitOptions.PodcastName,
                            matches.Select(x => x.Id).ToArray());
                    }

                    podcast = matches.Count == 1 ? matches[0] : null;
                    if (podcast == null && routesToParents)
                    {
                        // No podcast has the name: target a news organisation or TV show with it.
                        parent = await SlowStepTimer.Run(logger, "parent-lookup",
                            () => catalogueParentLookup.FindByName(submitOptions.PodcastName));
                    }
                }
                else
                {
                    // Same channel-owner rule as discovery (IEpisodeUrlRouter). A staged submit may have routed and
                    // categorised this URL already; that pair is reused only when every input still matches (#1697).
                    var precomputed = submitOptions.Precomputed is { } pair
                        && pair.Matches(url, indexingContext, submitOptions)
                            ? pair
                            : null;
                    var route = precomputed?.OwnerRoute
                        ?? await SlowStepTimer.Run(logger, "owner-route",
                            () => episodeUrlRouter.RouteByOwner(url, indexingContext));
                    owner = route.Owner;
                    podcast = route.Podcast;
                    parent = route.Parent;
                    ownerRouted = true;
                    precomputedCategorised = precomputed?.Categorised;
                }

                if (podcast != null && podcast.IsRemoved())
                {
                    logger.LogWarning("Podcast with id '{podcastId}' is removed.", podcast.Id);
                    return new SubmitResult(episodeResult, SubmitResultState.PodcastRemoved);
                }
            }

            if (podcast == null && parent == null && routesToParents && !ownerRouted)
            {
                // Never create a podcast for a channel / show a news organisation or TV show owns.
                parent = await SlowStepTimer.Run(logger, "parent-lookup",
                    () => episodeUrlRouter.FindOwningParent(url, owner, indexingContext));
            }

            if (catalogueOwner != null && CatalogueOwnershipGuard.Blocks(catalogueOwner, parent))
            {
                // A TV episode / news report owns the URL, and there is no parent or a different parent to submit it
                // under. Only its own parent's submitter matches and enriches the stored item; anything else would
                // file a podcast episode or a second TV episode / news report.
                return CatalogueOwned(url, catalogueOwner);
            }

            if (parent != null)
            {
                if (parent.IsRemoved)
                {
                    logger.LogWarning("{Kind} with id '{ParentId}' (or its owning organisation) is removed.", parent.Kind, parent.Parent.Id);
                    return new SubmitResult(
                        episodeResult,
                        SubmitResultState.PodcastRemoved,
                        ContentKind: parent.ContentKind);
                }

                logger.LogInformation(
                    "Submit of '{Url}' routed to {Kind} '{ParentName}' ({ParentId}).",
                    url, parent.Kind, parent.Parent.Name, parent.Parent.Id);
                return await SlowStepTimer.Run(logger, "parent-submit",
                    () => catalogueParentSubmitter.Submit(parent, url, indexingContext, submitOptions));
            }

            // The owner-routed branch reuses the caller's categorisation when it has one (#1697): the same podcast input.
            var categorisedItem = ownerRouted && precomputedCategorised is not null
                ? precomputedCategorised
                : await SlowStepTimer.Run(logger, "categorise", () => urlCategoriser.Categorise(
                    podcast,
                    url,
                    indexingContext,
                    submitOptions.MatchOtherServices,
                    submitOptions.PrefetchedMeta,
                    forceMetaExtract: submitOptions.RefreshMeta));

            if (submitContentTypes?.Value?.Enabled == true && submitOptions.ClassificationSignals is null)
            {
                submitOptions = submitOptions with
                {
                    ClassificationSignals = SubmitContentClassifier.FromSubmission(url, categorisedItem)
                };
            }

            var submitResult = await SlowStepTimer.Run(logger, "process-categorised-item",
                () => categorisedItemProcessor.ProcessCategorisedItem(categorisedItem, submitOptions));

            if (submitResult.EpisodeResult is SubmitResultState.Created or SubmitResultState.Enriched)
            {
                if (submitResult.Episode == null && submitResult.PlayableId == null)
                {
                    logger.LogError(
                        "Submit completed with episode state '{EpisodeResult}' but no episode instance. Url: '{Url}', PodcastId: '{PodcastId}', CreatePodcast: {CreatePodcast}. Result: {SubmitResult}.",
                        submitResult.EpisodeResult,
                        url,
                        submitOptions.PodcastId,
                        submitOptions.CreatePodcast,
                        submitResult);
                }
                else if (submitResult.Episode != null)
                {
                    logger.LogInformation(
                        "Submit completed with episode state '{EpisodeResult}' and episode id '{EpisodeId}'. Url: '{Url}'.",
                        submitResult.EpisodeResult,
                        submitResult.Episode.Id,
                        url);
                }
                else
                {
                    logger.LogInformation(
                        "Submit completed with content kind '{ContentKind}' and playable id '{PlayableId}'. Url: '{Url}'.",
                        submitResult.ContentKind,
                        submitResult.PlayableId,
                        url);
                }
            }

            return submitResult;
        }
        catch (AmbiguousPodcastNameException)
        {
            throw;
        }
        catch (AmbiguousParentNameException)
        {
            throw;
        }
        catch (SubmitPodcastNotFoundException)
        {
            throw;
        }
        catch (SubmitParentNotFoundException)
        {
            throw;
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (HttpRequestException e)
        {
            logger.LogError(e, "Error ingesting '{url}'. Http-request-exception with status: '{status}'", url,
                e.StatusCode);
            throw;
        }
        catch (Exception e)
        {
            logger.LogError(e, "Error ingesting '{url}'.", url);
            return new SubmitResult(SubmitResultState.None, SubmitResultState.None);
        }
    }

    private SubmitResult CatalogueOwned(Uri url, CatalogueServiceUrlOwner owner)
    {
        logger.LogInformation(
            "Submit of '{Url}' skipped: already in the catalogue as {ContentKind} '{PlayableId}'.",
            url, owner.ContentKind, owner.PlayableId);
        return new SubmitResult(
            SubmitResultState.EpisodeAlreadyExists,
            SubmitResultState.None,
            ContentKind: owner.ContentKind,
            PlayableId: owner.PlayableId);
    }

    /// <summary>Spotify, YouTube or Apple Podcasts: the URLs that can be routed to a news organisation or TV show.</summary>
    public static bool IsPodcastPlatformUrl(Uri url) => EpisodeUrlRouter.IsPodcastPlatformUrl(url);

    /// <summary>
    /// Podcast platforms or a recognised streaming URL for hub filing
    /// (TvShowEpisode under a TV show, NewsReport under a news organisation).
    /// </summary>
    public static bool CanFileUnderCatalogueParent(Uri url) => EpisodeUrlRouter.CanFileUnderCatalogueParent(url);

    /// <summary>
    /// The curator chose the news organisation / TV show (by id). No podcast lookup, no owner routing, and never a
    /// podcast: a missing parent is <see cref="SubmitParentNotFoundException"/>.
    /// </summary>
    private async Task<SubmitResult> SubmitToParentTarget(
        CatalogueParentTarget target,
        Uri url,
        IndexingContext indexingContext,
        SubmitOptions submitOptions,
        CatalogueServiceUrlOwner? catalogueOwner)
    {
        if (!CanFileUnderCatalogueParent(url))
        {
            // SubmitUrlService answers this with a 400 first; this guard keeps other callers from reaching the categoriser.
            throw new InvalidOperationException(
                $"Only Spotify, YouTube, Apple Podcasts, or a recognised streaming service URL can be filed as a TvShowEpisode or NewsReport (under {target.Kind}); got '{url}'.");
        }

        var parent = await SlowStepTimer.Run(logger, "parent-lookup",
            () => catalogueParentLookup.FindById(target.Kind, target.Id));
        if (parent == null)
        {
            logger.LogWarning("Submit of '{Url}' targeted {Kind} '{ParentId}' which does not exist.", url, target.Kind,
                target.Id);
            throw new SubmitParentNotFoundException(target.Kind, target.Id);
        }

        if (catalogueOwner != null && CatalogueOwnershipGuard.Blocks(catalogueOwner, parent))
        {
            // The URL already belongs to a TV episode / news report under a different parent.
            return CatalogueOwned(url, catalogueOwner);
        }

        if (!string.IsNullOrWhiteSpace(target.Name) &&
            !string.Equals(target.Name.Trim(), parent.Parent.Name, StringComparison.OrdinalIgnoreCase))
        {
            logger.LogWarning(
                "Submit of '{Url}' targeted {Kind} '{ParentId}' as '{TargetName}', but it is named '{ParentName}'; filing by id.",
                url, target.Kind, target.Id, target.Name, parent.Parent.Name);
        }

        if (parent.IsRemoved)
        {
            logger.LogWarning("{Kind} with id '{ParentId}' (or its owning organisation) is removed.", parent.Kind, parent.Parent.Id);
            return new SubmitResult(SubmitResultState.None, SubmitResultState.PodcastRemoved,
                ContentKind: parent.ContentKind);
        }

        logger.LogInformation("Submit of '{Url}' filed under {Kind} '{ParentName}' ({ParentId}) by the curator.",
            url, parent.Kind, parent.Parent.Name, parent.Parent.Id);
        return await SlowStepTimer.Run(logger, "parent-submit",
            () => catalogueParentSubmitter.Submit(parent, url, indexingContext, submitOptions));
    }
}
