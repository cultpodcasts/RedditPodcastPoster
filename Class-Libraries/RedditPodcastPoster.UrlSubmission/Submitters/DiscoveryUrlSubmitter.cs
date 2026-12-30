using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Episodes.Logging;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Adaptors;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Processors;
using RedditPodcastPoster.UrlSubmission.Services;
using Podcast = RedditPodcastPoster.Models.Podcasts.Podcast;

namespace RedditPodcastPoster.UrlSubmission.Submitters;

/// <summary>
/// Ingests a discovery result (curator submit and supervisor apply). Each URL is routed with the same channel-owner
/// rule as the toolbar submit (<see cref="IEpisodeUrlRouter"/>): when a news organisation or TV show owns the
/// channel / show, the item is stored under it as a news report / TV episode and no podcast is created.
/// </summary>
public class DiscoveryUrlSubmitter(
    IEpisodeUrlRouter episodeUrlRouter,
    IDiscoveryResultProcessor discoveryResultProcessor,
    ICatalogueParentSubmitter catalogueParentSubmitter,
    ICatalogueParentLookup catalogueParentLookup,
    ISubmitResultAdaptor submitResultAdaptor,
    IPodcastRepository podcastRepository,
    ILogger<DiscoveryUrlSubmitter> logger
) : IDiscoveryUrlSubmitter
{
    public async Task<DiscoverySubmitResult> Submit(
        DiscoveryResult discoveryResult,
        IndexingContext indexingContext,
        SubmitOptions submitOptions)
    {
        if (!discoveryResult.Urls.Any())
        {
            return new DiscoverySubmitResult(DiscoverySubmitResultState.NoUrls);
        }

        // Discovery path always tags creates as Discovery regardless of caller-supplied CreationSource.
        submitOptions = submitOptions with { CreationSource = EpisodeCreationSource.Discovery };

        if (submitOptions.Parent is { } target)
        {
            var parent = await catalogueParentLookup.FindById(target.Kind, target.Id);
            if (parent == null)
            {
                throw new SubmitParentNotFoundException(target.Kind, target.Id);
            }

            Uri[] urls =
            [
                .. new Uri?[] { discoveryResult.Urls.Spotify, discoveryResult.Urls.Apple, discoveryResult.Urls.YouTube }
                    .Where(url => url != null)
                    .Select(url => url!)
            ];
            var routes = urls
                .Select(url => new RoutedUrl(url, new EpisodeUrlRoute(Owner: null, Podcast: null, parent)))
                .ToArray();
            return await SubmitToParent(discoveryResult, routes, indexingContext, submitOptions);
        }

        var spotify = await Route(discoveryResult.Urls.Spotify, indexingContext, submitOptions.PodcastId);
        var apple = await Route(discoveryResult.Urls.Apple, indexingContext, submitOptions.PodcastId);
        var youTube = await Route(discoveryResult.Urls.YouTube, indexingContext, submitOptions.PodcastId);
        RoutedUrl?[] routed = [spotify, apple, youTube];
        var present = routed.Where(x => x != null).Select(x => x!).ToArray();

        var parentRoutes = present.Where(x => x.Route.Parent != null).ToArray();
        if (parentRoutes.Length > 0)
        {
            var parentIds = parentRoutes.Select(x => x.Route.Parent!.Parent.Id).Distinct().ToArray();
            var podcastIds = present.Where(x => x.Route.Podcast != null).Select(x => x.Route.Podcast!.Id).Distinct()
                .ToArray();
            if (parentIds.Length > 1 || podcastIds.Length > 0)
            {
                logger.LogWarning(
                    "Discovery-result '{DiscoveryResultId}' urls belong to different owners: news organisations / TV shows {ParentIds}, podcasts {PodcastIds}.",
                    discoveryResult.Id, string.Join(",", parentIds), string.Join(",", podcastIds));
                return new DiscoverySubmitResult(DiscoverySubmitResultState.DifferentPodcasts);
            }

            return await SubmitToParent(discoveryResult, parentRoutes, indexingContext, submitOptions);
        }

        Podcast? spotifyPodcast = spotify?.Route.Podcast,
            applePodcast = apple?.Route.Podcast,
            youTubePodcast = youTube?.Route.Podcast;
        Podcast?[] podcasts = [spotifyPodcast, applePodcast, youTubePodcast];
        IEnumerable<Podcast> foundPodcasts = podcasts.Where(x => x != null)!;
        var areSame = foundPodcasts.All(x => x.Id == foundPodcasts.First().Id);
        if (!areSame)
        {
            return new DiscoverySubmitResult(DiscoverySubmitResultState.DifferentPodcasts);
        }

        var submitResult = await discoveryResultProcessor.CreateSubmitResult(discoveryResult, indexingContext,
            submitOptions, spotifyPodcast, applePodcast, youTubePodcast);
        // #1909: the chosen film holds a different Spotify / Apple link. Reported by the probe (the curation preflight
        // answers 409 before anything is claimed) and thrown on a real ingest, where it is the item's error. Nothing
        // was written either way.
        if (submitResult.FilmServiceLinkConflict is { } filmConflict)
        {
            if (submitOptions.LanguageProbe)
            {
                return new DiscoverySubmitResult(
                    DiscoverySubmitResultState.LanguageProbeClear,
                    ContentKind: submitResult.ContentKind,
                    PlayableId: submitResult.PlayableId,
                    FilmServiceLinkConflict: filmConflict);
            }

            throw new InvalidOperationException(
                $"Discovery-result '{discoveryResult.Id}' was not attached to the film: {filmConflict.Message}");
        }

        if (submitOptions.LanguageProbe ||
            submitResult.LanguageHold != null ||
            submitResult.IdentityHold != null)
        {
            return ProbeResult(submitResult);
        }

        // A redirect-source name refusal (#1792): the film / TV show / news organisation this result would create has a
        // name that is a live redirect source (Blocked), or the redirect store could not be read (Unavailable, retryable).
        // Nothing was written. The message tells the curator which, so a retryable one is told to retry.
        if (submitResult.NameRedirectRefusal is { } redirectRefusal)
        {
            throw new InvalidOperationException(
                $"Discovery-result '{discoveryResult.Id}' was classified as {submitResult.ContentKind} but could not be created " +
                (redirectRefusal.IsRetryable
                    ? $"(retryable, retry shortly): {redirectRefusal.Message}"
                    : $"(not retryable until the name or the stale redirect is changed): {redirectRefusal.Message}"));
        }

        // Another film already holds the name: nothing was written. The curator can attach to that film instead.
        if (submitResult.FilmNameConflict is { } nameConflict)
        {
            throw new InvalidOperationException(
                $"Discovery-result '{discoveryResult.Id}' was not created as a film: {nameConflict.Message} (film '{nameConflict.FilmId}').");
        }

        // Defensive: otherwise Reject / RequiresCurator come only from Netflix title hubs and Vimeo, which a discovery
        // URL (Spotify / Apple / YouTube) cannot be today. A readable reason beats the adaptor's "Unknown state".
        if (submitResult.Rejected || submitResult.RequiresCurator)
        {
            throw new InvalidOperationException(
                $"Discovery-result '{discoveryResult.Id}' was classified as {submitResult.ContentKind} but " +
                (submitResult.Rejected
                    ? submitResult.RejectionMessage ?? "the URL is not accepted for submit."
                    : "needs a curator to confirm it."));
        }

        if (IsKind(submitResult.ContentKind) &&
            submitResult is { EpisodeResult: SubmitResultState.None, PodcastResult: SubmitResultState.None })
        {
            // Defensive: classified as a film / TV show episode / news report, but nothing could be stored (no
            // resolved non-podcast item). Not reachable from discovery today.
            throw new InvalidOperationException(
                $"Discovery-result '{discoveryResult.Id}' was classified as {submitResult.ContentKind} but no {submitResult.ContentKind} could be stored.");
        }

        var state = submitResultAdaptor.ToDiscoverySubmitResultState(submitResult);
        return KindOrEpisodeResult(state, submitResult);
    }

    /// <summary>
    /// The podcast pipeline result, carrying a kind-classified film / TV show episode / news report (created by
    /// <see cref="CatalogueKindSubmitter"/> from the discovery classification signals) so the curation host records
    /// its id and kind and indexes it now. A podcast episode keeps a null content kind, so the host still indexes it
    /// through the episodes container.
    /// </summary>
    private static DiscoverySubmitResult KindOrEpisodeResult(
        DiscoverySubmitResultState state,
        SubmitResult submitResult)
    {
        if (!IsKind(submitResult.ContentKind))
        {
            // A podcast episode that already owns the URL comes back from the kind submitter as an id only: keep it
            // (with a null content kind) so the host still records the episode.
            return new DiscoverySubmitResult(
                state,
                submitResult.Episode,
                PlayableId: submitResult.Episode == null ? submitResult.PlayableId : null);
        }

        return new DiscoverySubmitResult(
            state,
            ContentKind: submitResult.ContentKind,
            PlayableId: submitResult.PlayableId,
            // A film has no parent; a TV show episode / news report's search source carries its parent's id.
            ParentId: submitResult.CatalogueSearchSource?.Parent.Id,
            CatalogueSearchSource: submitResult.CatalogueSearchSource,
            FilmSearchSource: submitResult.FilmSearchSource);
    }

    /// <summary>
    /// Routes the URL by its owner. When that is ambiguous (several playlist-scoped podcasts share the YouTube channel and
    /// none holds the video) and the curator chose one of the named candidates (<paramref name="chosenPodcastId"/>, the
    /// answer to a discovery identity hold, #1703), the chosen podcast keeps the URL. A choice that is not one of the
    /// candidates, and any ambiguity with no choice, still throws, so a choice never overrides a decided owner.
    /// </summary>
    private async Task<RoutedUrl?> Route(Uri? url, IndexingContext indexingContext, Guid? chosenPodcastId)
    {
        if (url == null)
        {
            return null;
        }

        try
        {
            return new RoutedUrl(url, await episodeUrlRouter.RouteByOwner(url, indexingContext));
        }
        catch (AmbiguousPodcastNameException ex) when
            (chosenPodcastId is { } chosen && ex.PodcastIds.Contains(chosen))
        {
            var podcast = await podcastRepository.GetPodcast(chosen) ?? throw new SubmitPodcastNotFoundException(chosen);
            logger.LogInformation(
                "'{Url}' is ambiguous between podcasts {PodcastIds}; the curator chose podcast '{PodcastId}'.",
                url, string.Join(", ", ex.PodcastIds), chosen);
            return new RoutedUrl(url, new EpisodeUrlRoute(Owner: null, Podcast: podcast, Parent: null));
        }
    }

    /// <summary>
    /// Stores the item under the news organisation / TV show through the toolbar's parent submitter: the first owned
    /// URL creates (or matches) the item; any other URL the same parent owns then enriches it. URLs the parent does not
    /// own are left to cross-service matching rather than filed under a channel / show that is not the parent's.
    /// </summary>
    private async Task<DiscoverySubmitResult> SubmitToParent(
        DiscoveryResult discoveryResult,
        IReadOnlyList<RoutedUrl> parentRoutes,
        IndexingContext indexingContext,
        SubmitOptions submitOptions)
    {
        var parent = parentRoutes[0].Route.Parent!;
        if (parent.IsRemoved)
        {
            throw new InvalidOperationException(
                $"{parent.Kind} '{parent.Parent.Name}' ({parent.Parent.Id}) (or its owning organisation) is removed and cannot take this discovery result.");
        }

        logger.LogInformation(
            "Discovery-result '{DiscoveryResultId}' routed to {Kind} '{ParentName}' ({ParentId}); no podcast is created.",
            discoveryResult.Id, parent.Kind, parent.Parent.Name, parent.Parent.Id);

        var result = await catalogueParentSubmitter.Submit(parent, parentRoutes[0].Url, indexingContext, submitOptions);
        if (submitOptions.LanguageProbe || result.LanguageHold != null || result.IdentityHold != null)
        {
            return ProbeResult(result);
        }

        var episodeResult = result.EpisodeResult;
        var playableId = result.PlayableId;
        var searchSource = result.CatalogueSearchSource;
        foreach (var other in parentRoutes.Skip(1))
        {
            try
            {
                // Once the item exists, an extra URL may only enrich it: discovery matched these URLs as one episode,
                // so a URL the item does not match must not become a second news report / TV episode.
                var options = playableId == null ? submitOptions : submitOptions with { EnrichOnly = true };
                var enriched = await catalogueParentSubmitter.Submit(parent, other.Url, indexingContext, options);
                if (enriched.PlayableId != null && playableId != null && enriched.PlayableId != playableId)
                {
                    logger.LogWarning(
                        "Discovery-result '{DiscoveryResultId}': '{Url}' matched {ContentKind} '{OtherPlayableId}', not '{PlayableId}'.",
                        discoveryResult.Id, other.Url, parent.ContentKind, enriched.PlayableId, playableId);
                    continue;
                }

                playableId ??= enriched.PlayableId;
                searchSource = enriched.CatalogueSearchSource ?? searchSource;
                episodeResult = Strongest(episodeResult, enriched.EpisodeResult);
            }
            catch (Exception e) when (e is InvalidOperationException or HttpRequestException or ArgumentException)
            {
                // The item is stored: a failed extra link must not mark the result as errored (a retry would be a no-op).
                logger.LogWarning(e,
                    "Discovery-result '{DiscoveryResultId}': could not add '{Url}' to {ContentKind} '{PlayableId}'.",
                    discoveryResult.Id, other.Url, parent.ContentKind, playableId);
            }
        }

        if (Rank(episodeResult) == 0)
        {
            throw new InvalidOperationException(
                $"{parent.Kind} '{parent.Parent.Name}' ({parent.Parent.Id}) owns the channel of this discovery result, but none of its URLs produced a {parent.ContentKind} (episode state '{episodeResult}').");
        }

        var state = submitResultAdaptor.ToDiscoverySubmitResultState(result with { EpisodeResult = episodeResult });
        return new DiscoverySubmitResult(
            state,
            ContentKind: parent.ContentKind,
            PlayableId: playableId,
            ParentId: parent.Parent.Id,
            CatalogueSearchSource: searchSource);
    }

    /// <summary>NewsReport is kept defensively: discovery's signals can reach only Film and TvShowEpisode.</summary>
    private static bool IsKind(string? contentKind) =>
        contentKind is SubmitClassification.Film or SubmitClassification.TvShowEpisode
            or SubmitClassification.NewsReport;

    /// <summary>The item's state across its URLs: Created, then Enriched, then EpisodeAlreadyExists, then anything else.</summary>
    private static SubmitResultState Strongest(SubmitResultState current, SubmitResultState next) =>
        Rank(next) > Rank(current) ? next : current;

    private static DiscoverySubmitResult ProbeResult(SubmitResult submitResult) =>
        new(
            submitResult.LanguageHold != null
                ? DiscoverySubmitResultState.LanguageDecisionRequired
                : submitResult.IdentityHold != null
                    ? DiscoverySubmitResultState.IdentityDecisionRequired
                    : DiscoverySubmitResultState.LanguageProbeClear,
            ContentKind: submitResult.ContentKind,
            PlayableId: submitResult.PlayableId,
            LanguageHold: submitResult.LanguageHold,
            IdentityHold: submitResult.IdentityHold);

    private static int Rank(SubmitResultState state) => state switch
    {
        SubmitResultState.Created => 3,
        SubmitResultState.Enriched => 2,
        SubmitResultState.EpisodeAlreadyExists => 1,
        _ => 0
    };

    private sealed record RoutedUrl(Uri Url, EpisodeUrlRoute Route);
}
