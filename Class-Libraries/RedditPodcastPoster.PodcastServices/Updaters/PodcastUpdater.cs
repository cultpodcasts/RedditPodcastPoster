using RedditPodcastPoster.EpisodeLookup;
using RedditPodcastPoster.Episodes.Matching.Candidates;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Catalogue.Episodes;
using RedditPodcastPoster.Catalogue.Podcasts;
using RedditPodcastPoster.Configuration.Options;
using RedditPodcastPoster.DependencyInjection;
using RedditPodcastPoster.Episodes.Logging;
using RedditPodcastPoster.Episodes.Matching;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Subjects;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Abstractions.Extensions;
using RedditPodcastPoster.PodcastServices.Abstractions.Heroes;
using RedditPodcastPoster.PodcastServices.Abstractions.Matching;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.Abstractions.Updaters;
using RedditPodcastPoster.PodcastServices.Enrichers;
using RedditPodcastPoster.PodcastServices.Merging;
using RedditPodcastPoster.PodcastServices.YouTube.Quota;
using RedditPodcastPoster.Text.EliminationTerms;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.Persistence.Abstractions.Auditing;

namespace RedditPodcastPoster.PodcastServices.Updaters;

public class PodcastUpdater(
    IPodcastRepository podcastRepository,
    IEpisodeRepository episodeRepository,
    IEpisodeMerger episodeMerger,
    IEpisodeProvider episodeProvider,
    IPodcastServicesEpisodeEnricher podcastServicesEpisodeEnricher,
    IPodcastFilter podcastFilter,
    IAsyncInstance<IEliminationTermsProvider> eliminationTermsProviderInstance,
    IOptions<PostingCriteria> postingCriteria,
    IYouTubeQuotaUsageTracker youTubeQuotaUsageTracker,
    IHeroEpisodePromoter heroEpisodePromoter,
    ICatalogueShowEpisodeCounts showEpisodeCounts,
    ICatalogueLookupMisses lookupMisses,
    IEpisodeLookupMissesStore episodeLookupMissesStore,
    IUrlMembershipLookup urlMembershipLookup,
    ITvShowRepository tvShowRepository,
    INewsOrganisationRepository newsOrganisationRepository,
    TimeProvider timeProvider,
    ILogger<PodcastUpdater> logger,
    ILogger<HeroAutoPromote> heroLogger)
    : IPodcastUpdater
{
    /// <summary>
    /// App Insights search key. Keep the formatted message starting with this text.
    /// </summary>
    public const string CatalogueOwnedUrlSkippedMessagePrefix = "Indexer skipped catalogue-owned URL:";

    /// <summary>
    /// Stable log prefix when the podcast row disappeared during this pass (a kind transfer deleted it after the
    /// pass had already read it). App Insights keys off it. <c>stage</c> is <c>save-episodes</c> or <c>save-podcast</c>.
    /// </summary>
    public const string PodcastGoneMessagePrefix = "IndexerPodcastGone";

    private static readonly string[] CatalogueServiceUrlKeys =
    [
        ServiceKeys.YouTube,
        ServiceKeys.Spotify,
        ServiceKeys.Apple
    ];

    /// <summary>
    /// Stable log prefix when a backlog confirm indexes the preview's episodes instead of discovering (#1656 / #1655).
    /// App Insights keys off it.
    /// </summary>
    public const string PreviewHandoffUsedMessagePrefix = "IndexerPreviewHandoffUsed";

    private const string SaveEpisodesStage = "save-episodes";
    private const string SavePodcastStage = "save-podcast";

    private readonly PostingCriteria _postingCriteria = postingCriteria.Value;

    public async Task<IndexPodcastResult> Update(Podcast podcast, bool enrichOnly, IndexingContext indexingContext)
    {
        // Every PodcastUpdater caller (hourly indexer, Api single-podcast index, Index CLI) is the Index flow.
        EpisodeLookupUseCases.ForIndex(indexingContext);
        var initialSkipSpotify = indexingContext.SkipSpotifyUrlResolving;
        var initialSkipYouTube = indexingContext.SkipYouTubeUrlResolving;
        var knownYouTubeExpensiveQuery = podcast.HasExpensiveYouTubePlaylistQuery();
        var knownYouTubeChannelSearchForbidden = podcast.HasYouTubeChannelSearchForbidden();
        var knownSpotifyExpensiveQuery = podcast.HasExpensiveSpotifyEpisodesQuery();
        var knownYouTubeIndexingHints = podcast.YouTubeIndexingHints?.Copy();
        IList<Episode> episodes;
        IList<Episode> fullScopeEpisodes;
        // Discovery branch: Apple/Spotify enrichment membership frozen from the merge read before MergeInPlace.
        IList<Episode>? episodesWithAssignedPlatformIds = null;
        EpisodeMergeResult mergeResult;
        var additionalYouTubeChannelFlagsChanged = false;
        var youTubePublishingDelay = podcast.YouTubePublishingDelay();

        var (releasedSince, repositoryReleasedSince) =
            ReleaseWindow(podcast, indexingContext, youTubePublishingDelay);

        logger.LogInformation("'{method}': Podcast '{podcastName}' {nameOfEnrichOnly}= '{enrichOnly}'.", 
            nameof(Update), podcast.Name, nameof(enrichOnly), enrichOnly);
        var cancellationToken = PodcastRunScope.Current.CancellationToken;
        // Index miss memory (#1558): seed known rows from the EpisodeLookupMisses document for skip checks.
        var existingMissDoc = await episodeLookupMissesStore.GetAsync(podcast.Id, cancellationToken);
        lookupMisses.Seed(podcast.Id, existingMissDoc?.Misses);
        var hadMissDocument = existingMissDoc != null;

        if (!enrichOnly)
        {
            var discovered = await DiscoverAndMerge(
                podcast,
                indexingContext,
                releasedSince,
                repositoryReleasedSince,
                youTubePublishingDelay,
                cancellationToken);
            episodesWithAssignedPlatformIds = discovered.EpisodesWithAssignedPlatformIds;
            episodes = discovered.Episodes;
            fullScopeEpisodes = discovered.FullScopeEpisodes;
            mergeResult = discovered.MergeResult;
            additionalYouTubeChannelFlagsChanged = discovered.AdditionalYouTubeChannelFlagsChanged;
        }
        else
        {
            PodcastRunScope.Current.ReportStage("cosmos-read-episodes");
            episodes = await episodeRepository
                .GetByPodcastId(podcast.Id, EpisodeCosmosFilters.ReleasedOnOrAfter(repositoryReleasedSince))
                .ToListAsync(cancellationToken);

            episodes = episodes
                .Where(x => EpisodeInIndexingScope(x, podcast, youTubePublishingDelay, releasedSince))
                .Where(episode =>
                    (!string.IsNullOrWhiteSpace(podcast.SpotifyId) &&
                     string.IsNullOrWhiteSpace(EpisodeServicePresence.SpotifyEpisodeId(episode))) ||
                    (podcast.HasYouTubeSource() &&
                     string.IsNullOrWhiteSpace(EpisodeServicePresence.YouTubeEpisodeId(episode))) ||
                    (podcast.AppleId.HasValue && EpisodeServicePresence.AppleEpisodeId(episode) is null)
                ).ToList();
            fullScopeEpisodes = episodes;
            mergeResult = EpisodeMergeResult.Empty;
        }

        if (podcast.HasIgnoreAllEpisodes())
        {
            foreach (var episode in mergeResult.AddedEpisodes)
            {
                episode.Ignored = true;
            }
        }

        // IndexRemoved keeps a Removed parent in hourly Index; new playables stay Removed by default (#1606).
        if (podcast.IsIndexRemoved())
        {
            foreach (var episode in mergeResult.AddedEpisodes)
            {
                episode.Removed = true;
            }
        }

        if (episodesWithAssignedPlatformIds == null)
        {
            PodcastRunScope.Current.ReportStage("cosmos-read-platform-identified");
            episodesWithAssignedPlatformIds = await episodeRepository
                .GetByPodcastId(
                    podcast.Id,
                    x => (x.Ids != null && x.Ids.Apple != null && x.Ids.Apple > 0) ||
                         (x.Ids != null && x.Ids.Spotify != null && x.Ids.Spotify != string.Empty))
                .ToListAsync(cancellationToken);
        }

        var enrichmentEpisodeContext =
            BuildEnrichmentEpisodeContext(fullScopeEpisodes, episodesWithAssignedPlatformIds);

        PodcastRunScope.Current.ReportStage("enrich", $"episodes={episodes.Count}");
        var enrichmentResult = await podcastServicesEpisodeEnricher.EnrichEpisodes(
            podcast, enrichmentEpisodeContext, episodes, indexingContext);
        // Past the budget, stop before any write; the next pass repeats the work. Each write below re-checks the token,
        // so an update abandoned by the indexer loop (still running in the background) never starts a Cosmos write
        // after its cancellation, even if a call ahead of the write ignored the token.
        cancellationToken.ThrowIfCancellationRequested();
        var eliminationTermsProvider = await eliminationTermsProviderInstance.GetAsync();
        var eliminationTerms = eliminationTermsProvider.GetEliminationTerms();
        var filterResult = podcastFilter.Filter(podcast, episodes, eliminationTerms.Terms);

        PodcastRunScope.Current.ReportStage(SaveEpisodesStage,
            $"enriched={enrichmentResult.UpdatedEpisodes.Count} filtered={filterResult.FilteredEpisodes.Count} merged={mergeResult.MergedEpisodes.Count} added={mergeResult.AddedEpisodes.Count}");
        // Kind transfer deletes the source podcast after the move. A pass that read the row before that delete
        // must not upsert it back, or save episodes under an id that no longer exists. One point-read (1 RU) before
        // the first write, and again before the podcast upsert.
        if (!await PodcastRowStillExists(podcast.Id, SaveEpisodesStage, cancellationToken))
        {
            await RecordPodcastQuotaImpactIfNeeded(podcast, enrichOnly, indexingContext, initialSkipYouTube);
            // Indexer.Index treats this result as persisted work and saves added, enriched, and filtered episodes.
            // Those writes have not happened; returning them would create episodes under the deleted podcast id.
            return new IndexPodcastResult(
                podcast,
                EpisodeMergeResult.Empty,
                new FilterResult([]),
                new EnrichmentResults([]),
                initialSkipSpotify != indexingContext.SkipSpotifyUrlResolving,
                initialSkipYouTube != indexingContext.SkipYouTubeUrlResolving);
        }

        // Persist enriched episodes
        if (enrichmentResult.UpdatedEpisodes.Any())
        {
            cancellationToken.ThrowIfCancellationRequested();
            await episodeRepository.Save(enrichmentResult.UpdatedEpisodes.Select(x => x.Episode));
        }

        // Persist filtered episodes (marked as removed)
        if (filterResult.FilteredEpisodes.Any())
        {
            cancellationToken.ThrowIfCancellationRequested();
            await episodeRepository.Save(filterResult.FilteredEpisodes.Select(x => x.Episode));
        }

        // Persist merged episodes
        if (mergeResult.MergedEpisodes.Any())
        {
            // Save the in-place merged existing episodes
            cancellationToken.ThrowIfCancellationRequested();
            using var actor = AuditActorAccessor.Refine(
                AuditTaskNames.IndexerPodcastMerge, AuditTaskNames.IndexerEnrichment);
            await episodeRepository.Save(mergeResult.MergedEpisodes.Select(x => x.Existing));
        }
        
        // Persist newly added episodes
        if (mergeResult.AddedEpisodes.Any())
        {
            foreach (var added in mergeResult.AddedEpisodes)
            {
                var service = EpisodeCreationLogger.ResolveCreatingService(added, podcast.ReleaseAuthority);
                EpisodeCreationLogger.LogCreated(
                    logger,
                    added,
                    podcast.Id,
                    EpisodeCreationSource.Indexer,
                    service,
                    caller: "PodcastUpdater.Update");
            }

            cancellationToken.ThrowIfCancellationRequested();
            await episodeRepository.Save(mergeResult.AddedEpisodes);

            if (podcast.AlwaysPromoteAsHero == true)
            {
                var utcNow = timeProvider.GetUtcNow().UtcDateTime;
                var cutoff = HeroAutoPromoteSelector.GetCutoff(utcNow);
                var heroIds = new List<Guid>();
                foreach (var added in mergeResult.AddedEpisodes)
                {
                    var skipReason = HeroAutoPromoteSelector.GetSkipReason(podcast, added, utcNow);
                    if (skipReason != HeroAutoPromoteSkipReason.None)
                    {
                        HeroAutoPromoteLogger.LogSkipped(
                            heroLogger,
                            skipReason,
                            EpisodeCreationSource.Indexer,
                            added.Id,
                            podcast.Id,
                            podcast.AlwaysPromoteAsHero,
                            release: added.ReleaseUtc,
                            cutoff: skipReason == HeroAutoPromoteSkipReason.OutsideWeekWindow
                                ? cutoff
                                : null,
                            episodeResult: "Created");
                        continue;
                    }

                    heroIds.Add(added.Id);
                }

                if (heroIds.Count > 0)
                {
                    HeroAutoPromoteLogger.LogAttempt(
                        heroLogger,
                        EpisodeCreationSource.Indexer,
                        podcast.Id,
                        heroIds);
                    cancellationToken.ThrowIfCancellationRequested();
                    await heroEpisodePromoter.PromoteAsync(heroIds);
                }
            }
        }

        var discoveredYouTubeExpensiveQuery = !knownYouTubeExpensiveQuery && podcast.HasExpensiveYouTubePlaylistQuery();
        var clearedYouTubeExpensiveQuery = knownYouTubeExpensiveQuery && !podcast.HasExpensiveYouTubePlaylistQuery();
        if (discoveredYouTubeExpensiveQuery)
        {
            logger.LogInformation(
                "Expensive YouTube Query found processing '{podcastName}' with id '{podcast.}' and youtube-channel-id '{podcastYouTubeChannelId}'.",
                podcast.Name, podcast.Id, podcast.YouTubeChannelId);
        }

        if (clearedYouTubeExpensiveQuery)
        {
            logger.LogWarning(
                "YouTube expensive-query flag cleared processing '{podcastName}' with id '{podcastId}' and youtube-playlist-id '{podcastYouTubePlaylistId}'; playlist is newest-first again.",
                podcast.Name, podcast.Id, podcast.YouTubePlaylistId);
        }

        var discoveredYouTubeChannelSearchForbidden = !knownYouTubeChannelSearchForbidden &&
                                                      podcast.HasYouTubeChannelSearchForbidden();
        if (discoveredYouTubeChannelSearchForbidden)
        {
            logger.LogInformation(
                "YouTube channel Search.List forbidden for podcast '{podcastName}' with id '{podcastId}' and youtube-channel-id '{podcastYouTubeChannelId}'; persisting uploads-playlist strategy.",
                podcast.Name, podcast.Id, podcast.YouTubeChannelId);
        }

        var discoveredSpotifyExpensiveQuery = !knownSpotifyExpensiveQuery && podcast.HasExpensiveSpotifyEpisodesQuery();
        var clearedSpotifyExpensiveQuery = knownSpotifyExpensiveQuery && !podcast.HasExpensiveSpotifyEpisodesQuery();
        if (discoveredSpotifyExpensiveQuery)
        {
            logger.LogInformation(
                "Expensive Spotify Query found processing '{podcastName}' with id '{podcastId}' and spotify-id '{podcastSpotifyId}'.",
                podcast.Name, podcast.Id, podcast.SpotifyId);
        }

        if (clearedSpotifyExpensiveQuery)
        {
            logger.LogWarning(
                "Spotify expensive-query flag cleared processing '{podcastName}' with id '{podcastId}' and spotify-id '{podcastSpotifyId}'; catalogue is newest-first again.",
                podcast.Name, podcast.Id, podcast.SpotifyId);
        }

        // A changed show size marks the podcast changed, so spotifyEpisodeCount / appleEpisodeCount stay fresh for the
        // episode lookup planner. A successful index pass saves the podcast anyway (LastIndexed), so this rarely adds a write.
        var showEpisodeCountsChanged = ApplyObservedShowEpisodeCounts(podcast);
        // Index miss memory (#1558): apply recorded/cleared misses onto EpisodeLookupMisses (separate Cosmos write).
        await PersistLookupMisses(
            podcast.Id, fullScopeEpisodes.Select(x => x.Id), hadMissDocument, cancellationToken);

        // The YouTube handler refreshes the hints after a full walk or uploads check; a bypassed pass still saves them.
        // A pass where an episode failed to merge keeps the previous hints, so the next pass offers that episode again
        // (moving the watermark and count past it would hide it from the uploads check until the daily full walk).
        if (mergeResult.FailedEpisodes.Any() &&
            !Equals(knownYouTubeIndexingHints, podcast.YouTubeIndexingHints))
        {
            logger.LogInformation(
                "YouTubeIndexingHints kept previous hints: podcast-id='{PodcastId}' failed-episodes='{FailedEpisodes}'.",
                podcast.Id, mergeResult.FailedEpisodes.Count());
            podcast.YouTubeIndexingHints = knownYouTubeIndexingHints;
        }

        var youTubeIndexingHintsChanged = !Equals(knownYouTubeIndexingHints, podcast.YouTubeIndexingHints);

        var spotifyBypassed = initialSkipSpotify != indexingContext.SkipSpotifyUrlResolving;
        var youTubeBypassed = initialSkipYouTube != indexingContext.SkipYouTubeUrlResolving;
        var youTubeDiscoveryBypassed = podcast.IsScheduledYouTubeDiscoveryBypassed(indexingContext);
        if (youTubeDiscoveryBypassed)
        {
            logger.LogInformation(
                "YouTube episode discovery bypassed for podcast '{podcastName}' with id '{podcastId}'; LastIndexed will not be updated.",
                podcast.Name, podcast.Id);
        }

        var indexSucceeded = !spotifyBypassed && !youTubeBypassed && !youTubeDiscoveryBypassed &&
                             !mergeResult.FailedEpisodes.Any();

        var podcastChanged = mergeResult.MergedEpisodes.Any() || mergeResult.AddedEpisodes.Any() ||
                             filterResult.FilteredEpisodes.Any() || enrichmentResult.UpdatedEpisodes.Any() ||
                             discoveredYouTubeExpensiveQuery || clearedYouTubeExpensiveQuery ||
                             discoveredYouTubeChannelSearchForbidden ||
                             discoveredSpotifyExpensiveQuery || clearedSpotifyExpensiveQuery ||
                             showEpisodeCountsChanged || youTubeIndexingHintsChanged ||
                             additionalYouTubeChannelFlagsChanged;

        if (indexSucceeded)
        {
            podcast.LastIndexed = timeProvider.GetUtcNow().UtcDateTime;
            podcastChanged = true;
        }

        if (podcastChanged)
        {
            // Update LatestReleased if new episodes were added or merged
            if (mergeResult.AddedEpisodes.Any())
            {
                var mostRecentAdded = mergeResult.AddedEpisodes.Max(x => x.ReleaseUtc);
                if (podcast.LatestReleased == null || mostRecentAdded > podcast.LatestReleased)
                {
                    podcast.LatestReleased = mostRecentAdded;
                }
            }

            if (mergeResult.MergedEpisodes.Any())
            {
                var mostRecentMerged = mergeResult.MergedEpisodes.Max(x => x.Existing.ReleaseUtc);
                if (podcast.LatestReleased == null || mostRecentMerged > podcast.LatestReleased)
                {
                    podcast.LatestReleased = mostRecentMerged;
                }
            }

            PodcastRunScope.Current.ReportStage(SavePodcastStage);
            cancellationToken.ThrowIfCancellationRequested();
            if (await PodcastRowStillExists(podcast.Id, SavePodcastStage, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await podcastRepository.Save(podcast);
            }
        }

        await RecordPodcastQuotaImpactIfNeeded(
            podcast,
            enrichOnly,
            indexingContext,
            initialSkipYouTube);

        return new IndexPodcastResult(
            podcast,
            mergeResult,
            filterResult,
            enrichmentResult,
            spotifyBypassed,
            youTubeBypassed);
    }

    /// <summary>
    /// Dry run of a full <see cref="Update"/> pass (cultpodcasts/RedditPodcastPoster#1433): same discovery, short-episode
    /// floor, merge and catalogue-ownership drop as <see cref="Update"/> (one shared <see cref="DiscoverAndMerge"/>), then
    /// the elimination terms a real pass would apply to what it adds. Nothing is saved: no episodes, no podcast row, no
    /// hero promotion and no YouTube quota record. In-memory mutations of the loaded podcast are discarded with it.
    /// </summary>
    public async Task<IndexPreviewResult> Preview(Podcast podcast, IndexingContext indexingContext)
    {
        EpisodeLookupUseCases.ForIndex(indexingContext);
        var youTubePublishingDelay = podcast.YouTubePublishingDelay();
        var (releasedSince, repositoryReleasedSince) =
            ReleaseWindow(podcast, indexingContext, youTubePublishingDelay);

        logger.LogInformation("'{method}': Podcast '{podcastName}' dry run.", nameof(Preview), podcast.Name);
        var cancellationToken = PodcastRunScope.Current.CancellationToken;
        var discovered = await DiscoverAndMerge(
            podcast,
            indexingContext,
            releasedSince,
            repositoryReleasedSince,
            youTubePublishingDelay,
            cancellationToken);

        var added = discovered.MergeResult.AddedEpisodes;
        var merged = discovered.MergeResult.MergedEpisodes.Select(x => x.NewDetails).ToList();
        if (podcast.HasIgnoreAllEpisodes())
        {
            foreach (var episode in added)
            {
                episode.Ignored = true;
            }
        }

        // IndexRemoved keeps a Removed parent in hourly Index; new playables stay Removed by default (#1606).
        if (podcast.IsIndexRemoved())
        {
            foreach (var episode in added)
            {
                episode.Removed = true;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var eliminationTermsProvider = await eliminationTermsProviderInstance.GetAsync();
        var eliminationTerms = eliminationTermsProvider.GetEliminationTerms();
        var filterResult = podcastFilter.Filter(podcast, added, eliminationTerms.Terms);
        var removedIds = filterResult.FilteredEpisodes.Select(x => x.Episode.Id).ToHashSet();
        var wouldAdd = added.Where(x => !removedIds.Contains(x.Id)).ToList();
        var newEpisodeCount = wouldAdd.Count;
        var ignoredEpisodeCount = wouldAdd.Count(x => x.Ignored);

        // Clear preview-only and in-place flags (IgnoreAllEpisodes, IndexRemoved, short-episode check, and
        // elimination filter) on every handed-off episode, and include cross-platform merge candidates so confirm
        // evaluates current podcast settings and reproduces both additions and cross-platform merges cleanly.
        var handoffEpisodes = added.Concat(merged).ToList();
        foreach (var episode in handoffEpisodes)
        {
            episode.Ignored = false;
            episode.Removed = false;
        }

        return new IndexPreviewResult(newEpisodeCount, ignoredEpisodeCount, handoffEpisodes);
    }

    private static (DateTime ReleasedSince, DateTime RepositoryReleasedSince) ReleaseWindow(
        Podcast podcast,
        IndexingContext indexingContext,
        TimeSpan youTubePublishingDelay)
    {
        if (!indexingContext.ReleasedSince.HasValue)
        {
            throw new InvalidOperationException($"Cannot index podcast with id '{podcast.Id}' without a released-since");
        }

        var releasedSince = indexingContext.ReleasedSince.Value;
        if (podcast.ReleaseAuthority == Service.YouTube)
        {
            releasedSince += youTubePublishingDelay;
        }

        var repositoryReleasedSince = youTubePublishingDelay < TimeSpan.Zero
            ? releasedSince
            : releasedSince - youTubePublishingDelay;
        return (releasedSince, repositoryReleasedSince);
    }

    private sealed record DiscoveredAndMerged(
        IList<Episode> Episodes,
        IList<Episode> FullScopeEpisodes,
        IList<Episode> EpisodesWithAssignedPlatformIds,
        EpisodeMergeResult MergeResult,
        bool AdditionalYouTubeChannelFlagsChanged);

    /// <summary>
    /// App Insights search key for one additional YouTube channel's discovery line on a podcast (#1615).
    /// </summary>
    public const string AdditionalYouTubeChannelMessagePrefix = "IndexerPodcastAdditionalYouTubeChannel";

    /// <summary>
    /// The read-only front half of a full pass, shared by <see cref="Update"/> and <see cref="Preview"/>: read stored
    /// episodes in the window, discover (main channel plus <see cref="Podcast.AdditionalYouTubeChannels"/>), apply the
    /// short-episode floor, merge, and drop catalogue-owned URLs.
    /// </summary>
    private async Task<DiscoveredAndMerged> DiscoverAndMerge(
        Podcast podcast,
        IndexingContext indexingContext,
        DateTime releasedSince,
        DateTime repositoryReleasedSince,
        TimeSpan youTubePublishingDelay,
        CancellationToken cancellationToken)
    {
        PodcastRunScope.Current.ReportStage("cosmos-read-episodes");
        var releaseScopedEpisodes = await episodeRepository
            .GetByPodcastId(podcast.Id, EpisodeCosmosFilters.ReleasedOnOrAfter(repositoryReleasedSince))
            .ToListAsync(cancellationToken);

        IList<Episode> newEpisodes;
        AdditionalYouTubeChannelsDiscovery additionalDiscovery;
        if (indexingContext.PreviewedEpisodes is { } previewed)
        {
            // Backlog confirm (#1656 / #1655): the preview already walked the catalogue and found these. Merge exactly
            // that set; the merge below still matches each against what is stored now, so an episode the hourly
            // indexer saved since the preview is merged, not duplicated. Episodes published after the preview are not
            // here by design: the next hourly run discovers them.
            PodcastRunScope.Current.ReportStage(
                "previewed-episodes", $"stored-in-window={releaseScopedEpisodes.Count} previewed={previewed.Count}");
            logger.LogWarning(
                "{Prefix} podcast-id='{PodcastId}' podcast-name='{PodcastName}' previewed-episodes='{PreviewedEpisodes}' stored-in-window='{StoredInWindow}'; discovery walk skipped.",
                PreviewHandoffUsedMessagePrefix, podcast.Id, podcast.Name, previewed.Count,
                releaseScopedEpisodes.Count);
            newEpisodes = previewed.ToList();
            additionalDiscovery = new AdditionalYouTubeChannelsDiscovery(newEpisodes, false);
        }
        else
        {
            PodcastRunScope.Current.ReportStage("discover-episodes", $"stored-in-window={releaseScopedEpisodes.Count}");
            newEpisodes = await episodeProvider.GetEpisodes(podcast, releaseScopedEpisodes, indexingContext);
            cancellationToken.ThrowIfCancellationRequested();
            additionalDiscovery = await DiscoverAdditionalYouTubeChannels(
                podcast, releaseScopedEpisodes, newEpisodes, indexingContext, cancellationToken);
            newEpisodes = additionalDiscovery.Episodes;
        }

        // Explicit podcast MinimumDuration always applies. Bypass only skips the global posting-criteria floor.
        var bypassGlobalShortCheck = podcast.BypassShortEpisodeChecking == true;
        var enforceMinimumDuration = podcast.MinimumDuration.HasValue || !bypassGlobalShortCheck;
        logger.LogInformation(
            "Podcast '{podcastName}' has enforceMinimumDuration= '{enforceMinimumDuration}' (bypassGlobalShortCheck= '{bypassGlobalShortCheck}', podcastMinimumDuration= '{podcastMinimumDuration}').",
            podcast.Name,
            enforceMinimumDuration,
            bypassGlobalShortCheck,
            podcast.MinimumDuration);
        if (enforceMinimumDuration)
        {
            var threshold = podcast.MinimumDuration ?? _postingCriteria.MinimumDuration;
            foreach (var newEpisode in newEpisodes)
            {
                newEpisode.Ignored = newEpisode.Length < threshold;
            }

            logger.LogInformation("Podcast '{podcastName}' has SkipShortEpisodes= '{SkipShortEpisodes}'.",
                podcast.Name, indexingContext.SkipShortEpisodes);
            // Podcast-level floor always drops under-duration episodes on index; otherwise honour SkipShortEpisodes.
            if (indexingContext.SkipShortEpisodes || podcast.MinimumDuration.HasValue)
            {
                RemoveIgnoredEpisodes(newEpisodes);
            }
        }

        PodcastRunScope.Current.ReportStage("merge", $"discovered={newEpisodes.Count}");
        var (mergeEpisodes, platformIdentified) =
            await IncludePlatformIdentifiedEpisodesForMerge(podcast.Id, releaseScopedEpisodes, cancellationToken);
        // Freeze Apple/Spotify membership before MergeInPlace mutates shared Episode refs from the merge read.
        // Filtering after merge would widen enrichment vs the old Cosmos re-read of unsaved documents.
        var episodesWithAssignedPlatformIds = platformIdentified.Where(HasAppleOrSpotifyId).ToList();
        // #2298: an upload that would be dropped below as another owner's must not be merged by late-publication clues.
        var heldElsewhere = await FindLateSuspectsHeldElsewhere(
            podcast, mergeEpisodes, newEpisodes, repositoryReleasedSince, cancellationToken);
        var mergeResult = episodeMerger.MergeEpisodes(podcast, mergeEpisodes, newEpisodes, heldElsewhere);
        // Channel-wide main and additional passes defer to playlist-scoped sibling podcasts on that channel (#1615 / #1370).
        await ExcludeSiblingPodcastVideos(
            podcast, podcast.YouTubeChannelId, podcast.YouTubePlaylistId, mergeResult.AddedEpisodes,
            repositoryReleasedSince, cancellationToken);
        foreach (var additionalChannel in podcast.AdditionalYouTubeChannels ?? [])
        {
            await ExcludeSiblingPodcastVideos(
                podcast, additionalChannel.YouTubeChannelId, additionalChannel.YouTubePlaylistId,
                mergeResult.AddedEpisodes, repositoryReleasedSince, cancellationToken);
        }

        await DropAddedEpisodesOwnedByCatalogue(podcast, mergeResult, cancellationToken);

        // Merge does not change `episodes` list membership, but MergeInPlace mutates existing Episode
        // objects (fill-missing Apple/Spotify/YouTube). New adds live only on mergeResult until saved.
        // Include them before enrichment and elimination filtering so new episodes are not evaluated
        // only on a later index pass.
        var fullScopeEpisodes = mergeEpisodes
            .Concat(mergeResult.AddedEpisodes)
            .Where(x => EpisodeInIndexingScope(x, podcast, youTubePublishingDelay, releasedSince))
            .ToList();

        // On a backlog confirm (#1656 preview-backed, #1661 any backlog confirm incl. a direct walk), scope enrichment
        // and elimination filtering to the episodes this pass added or merged so the confirm does not re-enrich the
        // entire stored back catalogue (ReleasedSince = epoch puts all of it in window) inside the on-demand budget.
        // Hourly / hub Index / Index CLI never set the backlog policy and keep the full in-window set.
        var episodes = !indexingContext.ScopesEnrichmentToAddedAndMerged
            ? fullScopeEpisodes
            : mergeResult.AddedEpisodes
                .Concat(mergeResult.MergedEpisodes.Select(x => x.Existing))
                .Where(x => EpisodeInIndexingScope(x, podcast, youTubePublishingDelay, releasedSince))
                .DistinctBy(x => x.Id)
                .ToList();

        return new DiscoveredAndMerged(
            episodes, fullScopeEpisodes, episodesWithAssignedPlatformIds, mergeResult,
            additionalDiscovery.FlagsChanged);
    }

    /// <summary>
    /// Multi-channel podcasts (#1615): after the main discovery, each additional channel is discovered as a whole
    /// channel or through its own optional playlist via a YouTube-only transient podcast. Videos join this pass's
    /// discovered list (de-duplicated by YouTube id). Per-channel indexer flags are copied back onto the entry so the
    /// podcast save persists them. A pass that skips YouTube skips these channels too.
    /// </summary>
    private async Task<AdditionalYouTubeChannelsDiscovery> DiscoverAdditionalYouTubeChannels(
        Podcast podcast,
        IReadOnlyList<Episode> existing,
        IList<Episode> discovered,
        IndexingContext indexingContext,
        CancellationToken cancellationToken)
    {
        var additionalChannels = (podcast.AdditionalYouTubeChannels ?? [])
            .Where(channel => !string.Equals(
                channel.YouTubeChannelId, podcast.YouTubeChannelId, StringComparison.Ordinal))
            .ToList();
        if (additionalChannels.Count == 0 || indexingContext.SkipYouTubeUrlResolving)
        {
            return new AdditionalYouTubeChannelsDiscovery(discovered, false);
        }

        var combined = new List<Episode>(discovered);
        var flagsChanged = false;
        var discoveredYouTubeIds = combined
            .Select(EpisodeServicePresence.YouTubeEpisodeId)
            .Where(id => id != null)
            .ToHashSet();
        foreach (var channel in additionalChannels)
        {
            var channelId = channel.YouTubeChannelId;
            cancellationToken.ThrowIfCancellationRequested();
            if (indexingContext.SkipYouTubeUrlResolving)
            {
                break;
            }

            PodcastRunScope.Current.ReportStage("discover-additional-youtube-channel", $"channel={channelId}");
            var transient = podcast.ToTransientPodcastForAdditionalYouTubeChannel(channelId);
            var found = await episodeProvider.GetEpisodes(transient, existing, indexingContext);
            var added = 0;
            foreach (var episode in found)
            {
                if (EpisodeServicePresence.YouTubeEpisodeId(episode) is { } youTubeId &&
                    !discoveredYouTubeIds.Add(youTubeId))
                {
                    continue;
                }

                combined.Add(episode);
                added++;
            }

            logger.LogInformation(
                "{Prefix} podcast-id='{PodcastId}' name='{PodcastName}' channel='{ChannelId}' playlist='{PlaylistId}' discovered='{Discovered}' added='{Added}'.",
                AdditionalYouTubeChannelMessagePrefix, podcast.Id, podcast.Name, channelId,
                channel.YouTubePlaylistId ?? string.Empty, found.Count, added);
            flagsChanged |= CaptureAdditionalChannelFlags(podcast, channel, transient);
        }

        return new AdditionalYouTubeChannelsDiscovery(combined, flagsChanged);
    }

    private bool CaptureAdditionalChannelFlags(
        Podcast podcast, AdditionalYouTubeChannel channel, Podcast transient)
    {
        if (channel.YouTubeChannelSearchForbidden == transient.YouTubeChannelSearchForbidden &&
            channel.YouTubePlaylistQueryIsExpensive == transient.YouTubePlaylistQueryIsExpensive)
        {
            return false;
        }

        logger.LogInformation(
            "{Prefix} podcast-id='{PodcastId}' name='{PodcastName}' channel='{ChannelId}' youtube-channel-search-forbidden='{SearchForbidden}' youtube-playlist-query-is-expensive='{PlaylistExpensive}'; stored for this channel.",
            AdditionalYouTubeChannelMessagePrefix, podcast.Id, podcast.Name, channel.YouTubeChannelId,
            transient.YouTubeChannelSearchForbidden, transient.YouTubePlaylistQueryIsExpensive);
        channel.YouTubeChannelSearchForbidden = transient.YouTubeChannelSearchForbidden;
        channel.YouTubePlaylistQueryIsExpensive = transient.YouTubePlaylistQueryIsExpensive;
        return true;
    }

    private sealed record AdditionalYouTubeChannelsDiscovery(IList<Episode> Episodes, bool FlagsChanged);

    /// <summary>
    /// When this podcast indexes a whole YouTube channel (main or additional), videos already held by a
    /// playlist-scoped sibling podcast on that channel stay with the sibling (#1615 / #1370 parity with
    /// <c>CatalogueParentsUpdater.ExcludeSiblingPodcastVideos</c>). Playlist-scoped passes skip the check.
    /// </summary>
    private async Task ExcludeSiblingPodcastVideos(
        Podcast self,
        string? channelId,
        string? playlistId,
        IList<Episode> added,
        DateTime releasedSince,
        CancellationToken cancellationToken)
    {
        var (held, siblings) =
            await FindSiblingHeldVideos(self, channelId, playlistId, added, releasedSince, cancellationToken);
        if (held.Count == 0)
        {
            return;
        }

        logger.LogInformation(
            "Podcast '{PodcastName}' ({PodcastId}): skipped {Count} video(s) already held by playlist-scoped sibling podcast(s) {PodcastIds} on channel '{ChannelId}'.",
            self.Name, self.Id, held.Count, string.Join(", ", siblings.Select(x => x.Id)), channelId);
        for (var i = added.Count - 1; i >= 0; i--)
        {
            if (EpisodeServicePresence.YouTubeEpisodeId(added[i]) is { } id && held.Contains(id))
            {
                added.RemoveAt(i);
            }
        }
    }

    private async Task<(HashSet<string> Held, List<Podcast> Siblings)> FindSiblingHeldVideos(
        Podcast self,
        string? channelId,
        string? playlistId,
        IEnumerable<Episode> incoming,
        DateTime releasedSince,
        CancellationToken cancellationToken)
    {
        var held = new HashSet<string>();
        var incomingYouTubeIds = incoming
            .Select(EpisodeServicePresence.YouTubeEpisodeId)
            .Where(id => id != null)
            .ToHashSet();
        if (string.IsNullOrWhiteSpace(channelId) || !string.IsNullOrWhiteSpace(playlistId) ||
            incomingYouTubeIds.Count == 0)
        {
            return (held, []);
        }

        var siblings = (await podcastRepository
                .GetAllBy(PodcastCosmosFilters.HoldsYouTubeChannel(channelId))
                .ToListAsync(cancellationToken))
            .Where(p => p.Id != self.Id &&
                        !string.IsNullOrWhiteSpace(CatalogueParentYouTubeChannels.Of(p).PlaylistIdOn(channelId)))
            .ToList();
        foreach (var sibling in siblings)
        {
            await foreach (var episode in episodeRepository.GetByPodcastId(
                               sibling.Id, EpisodeCosmosFilters.ReleasedOnOrAfter(releasedSince))
                               .WithCancellation(cancellationToken))
            {
                if (EpisodeServicePresence.YouTubeEpisodeId(episode) is { } id && incomingYouTubeIds.Contains(id))
                {
                    held.Add(id);
                }
            }
        }

        return (held, siblings);
    }

    /// <summary>
    /// The late-publication suspects (#2298) that a playlist-scoped sibling podcast already holds, or whose URL a TV
    /// episode, news report or film owns. Writes and logs nothing: unmerged, they reach the checks on added episodes.
    /// </summary>
    private async Task<IReadOnlyCollection<Episode>> FindLateSuspectsHeldElsewhere(
        Podcast podcast,
        IList<Episode> existing,
        IList<Episode> incoming,
        DateTime releasedSince,
        CancellationToken cancellationToken)
    {
        var suspects = episodeMerger.FindLatePublicationSuspects(podcast, existing, incoming);
        if (suspects.Count == 0)
        {
            return [];
        }

        var siblingHeld = new HashSet<string>();
        var channels = (podcast.AdditionalYouTubeChannels ?? [])
            .Select(x => (x.YouTubeChannelId, x.YouTubePlaylistId))
            .Prepend((podcast.YouTubeChannelId, podcast.YouTubePlaylistId));
        foreach (var (channelId, playlistId) in channels)
        {
            var (held, _) = await FindSiblingHeldVideos(
                podcast, channelId, playlistId, suspects, releasedSince, cancellationToken);
            siblingHeld.UnionWith(held);
        }

        var heldElsewhere = new List<Episode>();
        foreach (var suspect in suspects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((EpisodeServicePresence.YouTubeEpisodeId(suspect) is { } id && siblingHeld.Contains(id)) ||
                await FindCatalogueOwnedServiceUrl(suspect, cancellationToken) is not null)
            {
                heldElsewhere.Add(suspect);
            }
        }

        return heldElsewhere;
    }

    private async Task DropAddedEpisodesOwnedByCatalogue(
        Podcast podcast,
        EpisodeMergeResult mergeResult,
        CancellationToken cancellationToken)
    {
        if (mergeResult.AddedEpisodes.Count == 0)
        {
            return;
        }

        var skipped = new List<Episode>();
        foreach (var added in mergeResult.AddedEpisodes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ownedUrl = await FindCatalogueOwnedServiceUrl(added, cancellationToken);
            if (ownedUrl is null)
            {
                continue;
            }

            skipped.Add(added);
            logger.LogInformation(
                CatalogueOwnedUrlSkippedMessagePrefix +
                " podcast-id='{PodcastId}' episode-id='{EpisodeId}' content-kind='{ContentKind}' url='{Url}'.",
                podcast.Id,
                added.Id,
                ownedUrl.Value.Owner.ContentKind,
                ownedUrl.Value.Url);
        }

        foreach (var episode in skipped)
        {
            mergeResult.AddedEpisodes.Remove(episode);
        }
    }

    private async Task<(CatalogueServiceUrlOwner Owner, Uri Url)?> FindCatalogueOwnedServiceUrl(
        Episode episode,
        CancellationToken cancellationToken)
    {
        foreach (var key in CatalogueServiceUrlKeys)
        {
            var url = EpisodeServicePresence.TryGetUrl(episode, key);
            if (url is null)
            {
                continue;
            }

            var owner = await urlMembershipLookup.FindCatalogueServiceUrlOwner(url, cancellationToken);
            if (owner is not null)
            {
                return (owner, url);
            }
        }

        return null;
    }

    /// <summary>
    /// Point-reads the podcast. When the row is gone, logs <see cref="PodcastGoneMessagePrefix"/> and reports whether
    /// a TvShow or NewsOrganisation now has the same id (the kind-transfer destination).
    /// </summary>
    private async Task<bool> PodcastRowStillExists(Guid podcastId, string stage, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (await podcastRepository.GetPodcast(podcastId) is not null)
        {
            // The point-read ignores the token. A budget cancel during that read must not continue into a write.
            cancellationToken.ThrowIfCancellationRequested();
            return true;
        }

        var movedTo = await MovedCatalogueParent(podcastId);
        if (movedTo is null)
        {
            logger.LogWarning(
                PodcastGoneMessagePrefix + " podcast-id={PodcastId} stage={Stage}",
                podcastId,
                stage);
        }
        else
        {
            logger.LogWarning(
                PodcastGoneMessagePrefix + " podcast-id={PodcastId} stage={Stage} moved-to={MovedTo}",
                podcastId,
                stage,
                movedTo);
        }

        return false;
    }

    private async Task<string?> MovedCatalogueParent(Guid podcastId)
    {
        if (await tvShowRepository.GetTvShow(podcastId) is not null)
        {
            return nameof(TvShow);
        }

        if (await newsOrganisationRepository.GetNewsOrganisation(podcastId) is not null)
        {
            return nameof(NewsOrganisation);
        }

        return null;
    }

    private async Task RecordPodcastQuotaImpactIfNeeded(
        Podcast podcast,
        bool enrichOnly,
        IndexingContext indexingContext,
        bool initialSkipYouTube)
    {
        if (initialSkipYouTube || !indexingContext.YouTubeQuotaExhausted)
        {
            return;
        }

        if (podcast.SkipEnrichingFromYouTube == true)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(podcast.YouTubeChannelId) &&
            string.IsNullOrWhiteSpace(podcast.YouTubePlaylistId))
        {
            return;
        }

        if (enrichOnly || !podcast.IsScheduledYouTubeDiscoveryBypassed(indexingContext))
        {
            await youTubeQuotaUsageTracker.RecordPodcastNotEnrichedDueToQuotaAsync();
            return;
        }

        await youTubeQuotaUsageTracker.RecordPodcastNotIndexedDueToQuotaAsync();
    }

    /// <summary>
    /// The in-memory equivalent of the Cosmos predicate for episodes that carry an Apple or Spotify id.
    /// Must stay identical to the predicate used on the enrich-only branch.
    /// </summary>
    private static bool HasAppleOrSpotifyId(Episode episode) =>
        episode.Ids is { } ids &&
        (ids.Apple is > 0 || !string.IsNullOrEmpty(ids.Spotify));

    private async Task<(IList<Episode> Episodes, IList<Episode> PlatformIdentified)>
        IncludePlatformIdentifiedEpisodesForMerge(
            Guid podcastId,
            IList<Episode> releaseScopedEpisodes,
            CancellationToken cancellationToken)
    {
        var platformIdentifiedEpisodes = await episodeRepository
            .GetByPodcastId(
                podcastId,
                x => (x.Ids != null && x.Ids.Apple != null && x.Ids.Apple > 0) ||
                     (x.Ids != null && x.Ids.Spotify != null && x.Ids.Spotify != string.Empty) ||
                     (x.Ids != null && x.Ids.YouTube != null && x.Ids.YouTube != string.Empty) ||
                     (x.Services != null && x.Services[ServiceKeys.Spotify].Url != null))
            .ToListAsync(cancellationToken);

        if (platformIdentifiedEpisodes.Count == 0)
        {
            return (releaseScopedEpisodes, platformIdentifiedEpisodes);
        }

        var knownIds = releaseScopedEpisodes.Select(x => x.Id).ToHashSet();
        var merged = releaseScopedEpisodes
            .Concat(platformIdentifiedEpisodes.Where(x => !knownIds.Contains(x.Id)))
            .ToList();
        return (merged, platformIdentifiedEpisodes);
    }

    private static IList<Episode> BuildEnrichmentEpisodeContext(
        IList<Episode> episodesToEnrich,
        IList<Episode> episodesWithAssignedPlatformIds)
    {
        var assignedById = episodesWithAssignedPlatformIds.ToDictionary(x => x.Id);
        var context = episodesToEnrich
            .Select(episode => assignedById.TryGetValue(episode.Id, out var assigned) ? assigned : episode)
            .ToList();

        var indexedIds = episodesToEnrich.Select(x => x.Id).ToHashSet();
        foreach (var assignedEpisode in episodesWithAssignedPlatformIds)
        {
            if (!indexedIds.Contains(assignedEpisode.Id))
            {
                context.Add(assignedEpisode);
            }
        }

        return context;
    }

    private bool EpisodeInIndexingScope(
        Episode episode,
        Podcast podcast,
        TimeSpan youTubePublishingDelay,
        DateTime releasedSince)
    {
        if (EpisodeReleaseTolerance.ShouldEnrichDespiteReleaseWindow(episode, podcast))
        {
            return ReduceToSinceIncorporatingPublishDelay(episode, youTubePublishingDelay, DateTime.MinValue);
        }

        return ReduceToSinceIncorporatingPublishDelay(episode, youTubePublishingDelay, releasedSince);
    }

    private bool ReduceToSinceIncorporatingPublishDelay(
        Episode episode,
        TimeSpan youTubePublishingDelay,
        DateTime releasedSince)
    {
        var cutoff = episode.ReleaseUtc + youTubePublishingDelay;
        if (youTubePublishingDelay < TimeSpan.Zero)
        {
            var hasReleasedOnYouTube = timeProvider.GetUtcNow().UtcDateTime >= cutoff;
            return episode.ReleaseUtc >= releasedSince && hasReleasedOnYouTube;
        }

        var inTimeframe = cutoff > releasedSince;
        return inTimeframe;
    }

    private void RemoveIgnoredEpisodes(IList<Episode> episodes)
    {
        var shortEpisodes = new List<Episode>();

        foreach (var newEpisode in episodes)
        {
            if (newEpisode.Ignored)
            {
                shortEpisodes.Add(newEpisode);
            }
        }

        foreach (var shortEpisode in shortEpisodes)
        {
            logger.LogInformation("Removing short-episode '{episodeTitle}'.", shortEpisode.Title);
            episodes.Remove(shortEpisode);
        }
    }

    /// <summary>
    /// Refreshes <see cref="Podcast.SpotifyEpisodeCount"/> and <see cref="Podcast.AppleEpisodeCount"/> from sizes the
    /// lookups observed this pass (each platform only from its own show id; never cross-used).
    /// </summary>
    private bool ApplyObservedShowEpisodeCounts(Podcast podcast)
    {
        var changed = false;
        if (!string.IsNullOrWhiteSpace(podcast.SpotifyId) &&
            showEpisodeCounts.TryGet(CataloguePlatforms.Spotify, podcast.SpotifyId, out var spotifyCount) &&
            podcast.SpotifyEpisodeCount != spotifyCount)
        {
            podcast.SpotifyEpisodeCount = spotifyCount;
            changed = true;
        }

        if (podcast.AppleId is { } appleId &&
            showEpisodeCounts.TryGet(CataloguePlatforms.Apple, appleId.ToString(System.Globalization.CultureInfo.InvariantCulture), out var appleCount) &&
            podcast.AppleEpisodeCount != appleCount)
        {
            podcast.AppleEpisodeCount = appleCount;
            changed = true;
        }

        return changed;
    }

    /// <summary>
    /// Applies Index miss-memory mutations onto the podcast's <see cref="EpisodeLookupMisses"/> document, drops
    /// entries whose episode left this pass's enrichment scope, and caps at 50 newest by
    /// <see cref="EpisodeLookupMiss.LastFullAttemptUtc"/>. Upserts when non-empty; deletes when empty (#1558).
    /// Separate from the podcast save.
    /// </summary>
    private async Task PersistLookupMisses(
        Guid podcastId,
        IEnumerable<Guid> enrichmentScopeEpisodeIds,
        bool hadMissDocument,
        CancellationToken cancellationToken)
    {
        const int maxMisses = 50;
        var list = lookupMisses.GetKnown(podcastId).Select(CloneMiss).ToList();
        var changed = false;

        if (lookupMisses.TryGetChanges(podcastId, out var mutations))
        {
            foreach (var mutation in mutations)
            {
                list.RemoveAll(m =>
                    m.EpisodeId == mutation.EpisodeId &&
                    m.Platform == mutation.Platform);
                if (!mutation.Clear)
                {
                    list.Add(new EpisodeLookupMiss
                    {
                        EpisodeId = mutation.EpisodeId,
                        Platform = mutation.Platform,
                        NewestCatalogueId = mutation.NewestCatalogueId,
                        ShowTotal = mutation.ShowTotal,
                        LastFullAttemptUtc = mutation.LastFullAttemptUtc ?? timeProvider.GetUtcNow().UtcDateTime
                    });
                }

                changed = true;
            }
        }

        var inScope = enrichmentScopeEpisodeIds as HashSet<Guid> ?? enrichmentScopeEpisodeIds.ToHashSet();
        var pruned = list.Where(m => inScope.Contains(m.EpisodeId)).ToList();
        if (pruned.Count != list.Count)
        {
            changed = true;
        }

        if (pruned.Count > maxMisses)
        {
            pruned = pruned
                .OrderByDescending(m => m.LastFullAttemptUtc)
                .Take(maxMisses)
                .ToList();
            changed = true;
        }

        if (!changed)
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (pruned.Count == 0)
        {
            if (hadMissDocument)
            {
                await episodeLookupMissesStore.DeleteAsync(podcastId, cancellationToken);
            }

            return;
        }

        await episodeLookupMissesStore.UpsertAsync(
            new EpisodeLookupMisses
            {
                Id = podcastId,
                Misses = pruned
            },
            cancellationToken);
    }

    private static EpisodeLookupMiss CloneMiss(EpisodeLookupMiss miss) => new()
    {
        EpisodeId = miss.EpisodeId,
        Platform = miss.Platform,
        NewestCatalogueId = miss.NewestCatalogueId,
        ShowTotal = miss.ShowTotal,
        LastFullAttemptUtc = miss.LastFullAttemptUtc
    };
}
