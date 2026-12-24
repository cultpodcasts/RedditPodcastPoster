using System.Linq.Expressions;
using Microsoft.Azure.Cosmos.Linq;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Catalogue.Episodes;
using RedditPodcastPoster.Catalogue.Podcasts;
using RedditPodcastPoster.Configuration.Options;
using RedditPodcastPoster.DependencyInjection;
using RedditPodcastPoster.EpisodeLookup;
using RedditPodcastPoster.Episodes.Matching; // pragma: allowlist secret
using RedditPodcastPoster.Episodes.Logging;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Caches;
using RedditPodcastPoster.PodcastServices.Abstractions.Extensions;
using RedditPodcastPoster.PodcastServices.Abstractions.Heroes;
using RedditPodcastPoster.PodcastServices.Abstractions.Matching;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.Abstractions.Updaters;
using RedditPodcastPoster.PodcastServices.Apple.Enrichers;
using RedditPodcastPoster.PodcastServices.Apple.Resolvers;
using RedditPodcastPoster.PodcastServices.Spotify.Enrichers;
using RedditPodcastPoster.PodcastServices.Spotify.Resolvers;
using RedditPodcastPoster.PodcastServices.YouTube.Resolvers;
using RedditPodcastPoster.Text.EliminationTerms;

namespace RedditPodcastPoster.PodcastServices.Updaters;

/// <summary>
/// Indexes TvShow, NewsOrganisation and NewsShow parents that kept auto-index discovery settings
/// (<see cref="CatalogueIndexingSource"/>) from their migrated podcast. Each parent becomes a
/// transient <see cref="Podcast"/>; its playables in the release window are projected to
/// <see cref="Episode"/> (provider ids derived from <c>services</c> URLs, since playables do
/// not store them). Discovery, merge, the minimum-duration rule and elimination terms are the
/// same as <see cref="PodcastUpdater"/>. New items are saved as TvShowEpisode / NewsReport;
/// merged and term-removed items update the stored playable. The parent's stored ignore-all-episodes, bypass-short
/// and minimum-duration settings apply as for a podcast (a news organisation is saved with bypass-short on when it
/// is created, see <see cref="CatalogueIndexingSource.ApplyNewsOrganisationCreationDefaults"/>). When the parent is flagged
/// <see cref="CatalogueIndexingSource.AlwaysPromoteAsHero"/>, new playables are appended to the homepage hero list
/// after they are saved (same <see cref="HeroAutoPromoteSelector"/> rule as <see cref="PodcastUpdater"/>).
/// <para>
/// Spotify / Apple catch-up: after discovery, playables in the window that lack a Spotify link (parent has a Spotify
/// show id) or an Apple link (parent has an Apple podcast id) are offered to the same
/// <see cref="ISpotifyEpisodeEnricher"/> / <see cref="IAppleEpisodeEnricher"/> that <see cref="PodcastUpdater"/> runs
/// through <c>IPodcastServicesEpisodeEnricher</c>, on every pass. Discovery alone cannot fill them: Spotify discovery
/// runs on every hourly pass (<c>HourlyIndexingSchedule</c>), so Apple discovery is skipped
/// whenever Spotify handled the pass, and YouTube-discovered playables still need Spotify / Apple links filled in.
/// The enrichers work on a copy of each
/// item and only its service links and ids are copied back, so title, description, release and length stay as stored
/// or as merged this pass. <see cref="EnrichmentRequest.Episodes"/> is the window plus the parent's stored items that
/// already hold a Spotify or Apple link (read once per pass, only when there is a candidate), so the enrichers' rule that
/// an id already owned by another item is never assigned again also covers links held outside the window. The
/// catch-up is bounded so it cannot eat the per-parent budget that discovery and the save need: at most
/// <see cref="AudioCatchUpMaxCandidatesPerPass"/> items per pass (newest first, then longest first so a full episode
/// claims its link before a shorter item of the same title when both are looked up). A shorter item is kept out of a
/// service while a strictly longer same-title item in the window still lacks that service and is not in this pass's
/// capped set, including when that longer item is outside the recency window, outside the newest few, or older than
/// this pass's release cutoff while still inside the matcher's same-day acceptance for catalogue parents (#1161;
/// one half-open release + missing-audio read of <c>[acceptance, repositoryReleasedSince)</c>; the provider cutoff
/// and the parent's whole history stay as they are). Only items released
/// in the last <see cref="AudioCatchUpRecency"/> are looked up, no item
/// shorter than <see cref="AudioCatchUpMinimumLength"/> (a clip is not looked up), and a soft stop once
/// <see cref="AudioCatchUpBudgetShare"/> of the pass budget has elapsed. A stopped or failed catch-up never fails the
/// pass. A Spotify rate limit hit during the catch-up does not mark the pass as bypassed (the bypass check uses the skip
/// flags as discovery left them), so <c>lastIndexed</c> still moves when discovery completed.
/// YouTube enrichment is not run for these kinds (YouTube discovery already covers them and quota is scarce).
/// </para>
/// <para>
/// On-demand enrich-only (#1400): a curator's index of a parent that is not auto-indexed but has a Spotify or Apple
/// id skips discovery, merge and elimination terms and runs only the catch-up above on the stored window, leaving
/// <c>lastIndexed</c> and <c>indexing</c> as stored (see <c>IndexOnDemand</c>). The hourly pass never selects such a
/// parent.
/// </para>
/// <para>
/// The parent itself is never upserted: only the Indexer-owned fields a pass changed
/// (<c>lastIndexed</c>, <c>latestReleased</c>, changed <c>indexing</c> members) are patched via
/// <see cref="CatalogueParentIndexerPatch"/>, so curator edits, renames and removals saved during the
/// pass survive, and an unchanged parent costs no write.
/// </para>
/// <para>
/// Each parent runs under the same per-podcast time budget as <see cref="PodcastsUpdater"/>
/// (<see cref="PodcastUpdateBudgetOptions"/>, #1070): its <see cref="PodcastRunScope.CancellationToken"/> is cancelled when
/// the budget elapses, every Cosmos write re-checks the token, and an update that ignores cancellation is abandoned
/// after the grace period. A slow news organisation therefore cannot hang the indexer activity. Stage lines use
/// <see cref="PodcastIndexingStageLog"/> (prefix <c>IndexerPodcastStage</c>, the parent id in <c>podcast-id</c>).
/// </para>
/// </summary>
public class CatalogueParentsUpdater(
    ITvShowRepository tvShowRepository,
    ITvShowEpisodeRepository tvShowEpisodeRepository,
    INewsOrganisationRepository newsOrganisationRepository,
    INewsShowRepository newsShowRepository,
    INewsReportRepository newsReportRepository,
    IPodcastRepository podcastRepository,
    IEpisodeRepository episodeRepository,
    IEpisodeProvider episodeProvider,
    IEpisodeMerger episodeMerger,
    IPodcastFilter podcastFilter,
    IAsyncInstance<IEliminationTermsProvider> eliminationTermsProviderInstance,
    IOptions<PostingCriteria> postingCriteria,
    IPodcastPassApiCache passApiCache,
    IParentIndexingLockStore indexingLockStore,
    IOptions<PodcastUpdateBudgetOptions> budgetOptions,
    IOptions<PodcastIndexingStageLogOptions> stageLogOptions,
    PodcastUpdateBudgetCutTracker budgetCutTracker,
    TimeProvider timeProvider,
    IHeroEpisodePromoter heroEpisodePromoter,
    ISpotifyEpisodeEnricher spotifyEpisodeEnricher,
    IAppleEpisodeEnricher appleEpisodeEnricher,
    ILogger<CatalogueParentsUpdater> logger,
    ILogger<HeroAutoPromote> heroLogger) : ICatalogueParentsUpdater
{
    /// <summary>Stable log prefix for a parent cut off by its time budget (App Insights keys off it).</summary>
    public const string BudgetExceededMessagePrefix = "IndexerCatalogueParentBudgetExceeded";

    /// <summary>
    /// Stable log prefix for a parent skipped because the podcast it was migrated from (same id) still exists: a
    /// half-finished kind transfer (App Insights keys off it).
    /// </summary>
    public const string SourcePodcastExistsMessagePrefix = "IndexerCatalogueParentSourcePodcastExists";

    /// <summary>Stable log prefix when an abandoned parent update finally finishes in the background.</summary>
    public const string AbandonedCompletedMessagePrefix = "IndexerCatalogueParentAbandonedCompleted";

    /// <summary>
    /// Stable log prefix when an on-demand index answers while its abandoned update is still running after the drain
    /// (the update may then fail once the request scope is disposed).
    /// </summary>
    public const string AbandonedOutlivesRequestMessagePrefix = "IndexerCatalogueParentAbandonedOutlivesRequest";

    /// <summary>
    /// Stable log prefix when a parent is skipped / refused because another index holds its lease
    /// (App Insights keys off it).
    /// </summary>
    public const string AlreadyRunningMessagePrefix = "IndexerParentIndexingAlreadyRunning";

    /// <summary>
    /// A marker with no heartbeat for this long belongs to an index that died.
    /// At least on-demand budget (<see cref="PodcastUpdateBudgetOptions.MaxOnDemandBudgetSeconds"/>) plus abandon
    /// grace and drain (~195s); five minutes covers that with margin.
    /// </summary>
    public static readonly TimeSpan IndexingLockStaleAfter = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How often the holder renews its marker while it works. Zero disables heartbeats: every holder must stay
    /// budget-capped under <see cref="IndexingLockStaleAfter"/> (on-demand ≤ ~195s; hourly uses
    /// <see cref="PodcastUpdateBudgetOptions.BudgetFor"/>). An expensive pass with
    /// <c>ExpensivePassBudgetMultiplier &lt;= 0</c> is unbounded and must not rely on Zero alone.
    /// </summary>
    public static readonly TimeSpan IndexingLockHeartbeatInterval = TimeSpan.Zero;

    private readonly PostingCriteria _postingCriteria = postingCriteria.Value;

    private readonly PodcastUpdateBudgetOptions _budget = budgetOptions.Value ?? new PodcastUpdateBudgetOptions();

    private readonly PodcastIndexingStageLogOptions _stageLogOptions =
        stageLogOptions.Value ?? new PodcastIndexingStageLogOptions();

    public async Task<Guid[]> GetIndexableParentIds()
    {
        // Not removed (incl. null #1102), or removed-but-IndexRemoved (#1606).
        var tvShows = await tvShowRepository
            .GetAllBy(x => ((!x.Removed.IsDefined() || x.Removed == null || x.Removed == false) ||
                            (x.IndexRemoved.IsDefined() && x.IndexRemoved == true)) &&
                           x.Indexing != null &&
                           (x.Indexing.IndexAllEpisodes ||
                            (x.Indexing.EpisodeIncludeTitleRegex != null && x.Indexing.EpisodeIncludeTitleRegex != "")))
            .ToListAsync();
        var organisations = await newsOrganisationRepository
            .GetAllBy(x => ((!x.Removed.IsDefined() || x.Removed == null || x.Removed == false) ||
                            (x.IndexRemoved.IsDefined() && x.IndexRemoved == true)) &&
                           x.Indexing != null &&
                           (x.Indexing.IndexAllEpisodes ||
                            (x.Indexing.EpisodeIncludeTitleRegex != null && x.Indexing.EpisodeIncludeTitleRegex != "")))
            .ToListAsync();
        var shows = await newsShowRepository
            .GetAllBy(x => ((!x.Removed.IsDefined() || x.Removed == null || x.Removed == false) ||
                            (x.IndexRemoved.IsDefined() && x.IndexRemoved == true)) &&
                           x.Indexing != null &&
                           (x.Indexing.IndexAllEpisodes ||
                            (x.Indexing.EpisodeIncludeTitleRegex != null && x.Indexing.EpisodeIncludeTitleRegex != "")))
            .ToListAsync();

        return tvShows.Where(IsIndexable).Select(x => x.Id)
            .Concat(organisations.Where(IsIndexable).Select(x => x.Id))
            .Concat(shows.Where(IsIndexable).Select(x => x.Id))
            .Distinct()
            .Order()
            .ToArray();
    }

    public async Task<bool> UpdateParents(Guid[] parentIds, IndexingContext indexingContext)
    {
        ArgumentNullException.ThrowIfNull(parentIds);
        if (!indexingContext.ReleasedSince.HasValue)
        {
            throw new InvalidOperationException("Cannot index catalogue parents without a released-since.");
        }

        // A pass that allows expensive queries (00 UTC primary pass) gets the scaled budget, as for podcasts.
        var expensivePass = !indexingContext.SkipExpensiveYouTubeQueries || !indexingContext.SkipExpensiveSpotifyQueries;
        var success = true;
        foreach (var parentId in parentIds)
        {
            try
            {
                var tvShow = await tvShowRepository.GetTvShow(parentId);
                if (tvShow is not null)
                {
                    if (IsIndexable(tvShow) && !await SourcePodcastStillExists("TvShow", tvShow))
                    {
                        var run = await IndexWithinBudget("TvShow", tvShow, tvShowRepository.GetTvShow,
                            (context, live, _) => IndexTvShow(live, context), indexingContext, expensivePass);
                        if (run.Status == ParentIndexRunStatus.TimedOut)
                        {
                            success = false;
                        }
                    }

                    continue;
                }

                var organisation = await newsOrganisationRepository.GetNewsOrganisation(parentId);
                if (organisation is not null && IsIndexable(organisation) &&
                    !await SourcePodcastStillExists("NewsOrganisation", organisation))
                {
                    var run = await IndexWithinBudget("NewsOrganisation", organisation,
                        newsOrganisationRepository.GetNewsOrganisation,
                        (context, live, _) => IndexNewsOrganisation(live, context), indexingContext, expensivePass);
                    if (run.Status == ParentIndexRunStatus.TimedOut)
                    {
                        success = false;
                    }

                    continue;
                }

                var newsShow = await newsShowRepository.GetNewsShow(parentId);
                if (newsShow is not null && IsIndexable(newsShow) &&
                    !await SourcePodcastStillExists("NewsShow", newsShow))
                {
                    var run = await IndexWithinBudget("NewsShow", newsShow,
                        newsShowRepository.GetNewsShow,
                        (context, live, _) => IndexNewsShow(live, context), indexingContext, expensivePass);
                    if (run.Status == ParentIndexRunStatus.TimedOut)
                    {
                        success = false;
                    }
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failure indexing catalogue parent with id '{ParentId}'.", parentId);
                success = false;
            }
            finally
            {
                passApiCache.Clear();
            }
        }

        return success;
    }

    public async Task<CatalogueParentIndexResult> IndexParent(Publisher parent, IndexingContext indexingContext)
    {
        ArgumentNullException.ThrowIfNull(parent);
        if (!indexingContext.ReleasedSince.HasValue)
        {
            throw new InvalidOperationException("Cannot index catalogue parents without a released-since.");
        }

        try
        {
            return parent switch
            {
                TvShow tvShow => await IndexOnDemand("TvShow", tvShow, tvShowRepository.GetTvShow,
                    (live, context, enrichOnly, report) => IndexTvShow(live, context, enrichOnly, report),
                    indexingContext),
                NewsOrganisation organisation => await IndexOnDemand("NewsOrganisation", organisation,
                    newsOrganisationRepository.GetNewsOrganisation,
                    (live, context, enrichOnly, report) => IndexNewsOrganisation(live, context, enrichOnly, report),
                    indexingContext),
                NewsShow show => await IndexOnDemand("NewsShow", show, newsShowRepository.GetNewsShow,
                    (live, context, enrichOnly, report) => IndexNewsShow(live, context, enrichOnly, report),
                    indexingContext),
                _ => throw new ArgumentException(
                    $"Only a TV show, a news organisation or a news show can be indexed, not '{parent.GetType().Name}'.",
                    nameof(parent))
            };
        }
        finally
        {
            // After IndexOnDemand, which waits (bounded) for an abandoned update to settle first.
            passApiCache.Clear();
        }
    }

    /// <summary>
    /// A curator's on-demand index of one parent. A removed parent is refused (<c>Removed</c>). An auto-indexed parent
    /// gets the full pass. A parent that is not auto-indexed (427 of 431 live news organisations, #1400) gets an
    /// <b>enrich-only</b> pass when it has a Spotify or Apple id, mirroring the podcast on-demand index
    /// (<c>Indexer.Index</c>): no discovery, no merge, no elimination terms, <c>lastIndexed</c> and <c>indexing</c>
    /// untouched; only the Spotify / Apple catch-up runs on the window's items. When that fills nothing the answer is
    /// <see cref="CatalogueParentIndexStatus.NothingToEnrich"/>. Without a Spotify or Apple id nothing can be done
    /// (<c>NotAutoIndexed</c>).
    /// </summary>
    private async Task<CatalogueParentIndexResult> IndexOnDemand<TParent>(
        string kind,
        TParent parent,
        Func<Guid, Task<TParent?>> reload,
        Func<TParent, IndexingContext, bool, AudioCatchUpReport, Task<IReadOnlyList<Playable>>> index,
        IndexingContext indexingContext) where TParent : Publisher
    {
        if (parent.IsRemoved() && !parent.IsIndexRemoved())
        {
            logger.LogWarning(
                "On-demand index: catalogue parent kind='{Kind}' id='{ParentId}' name='{ParentName}' is removed.",
                kind, parent.Id, parent.Name);
            return new CatalogueParentIndexResult(
                CatalogueParentIndexStatus.NotIndexable,
                NotIndexableReason: CatalogueParentNotIndexableReason.Removed);
        }

        if (parent is NewsShow show)
        {
            var owningOrganisation = await newsOrganisationRepository.GetNewsOrganisation(show.NewsOrganisationId);
            if (owningOrganisation is null || owningOrganisation.IsRemoved())
            {
                logger.LogWarning(
                    "On-demand index: catalogue parent kind='{Kind}' id='{ParentId}' name='{ParentName}' owning organisation '{OrgId}' is removed or missing.",
                    kind, parent.Id, parent.Name, show.NewsOrganisationId);
                return new CatalogueParentIndexResult(
                    CatalogueParentIndexStatus.NotIndexable,
                    NotIndexableReason: CatalogueParentNotIndexableReason.Removed);
            }
        }

        var enrichOnly = !IsIndexable(parent);
        if (enrichOnly && !HasAudioCatalogueId(parent))
        {
            logger.LogWarning(
                "On-demand index: catalogue parent kind='{Kind}' id='{ParentId}' name='{ParentName}' is not auto-indexed and has no Spotify or Apple id to enrich from.",
                kind, parent.Id, parent.Name);
            return new CatalogueParentIndexResult(
                CatalogueParentIndexStatus.NotIndexable,
                NotIndexableReason: CatalogueParentNotIndexableReason.NotAutoIndexed);
        }

        if (await SourcePodcastStillExists(kind, parent))
        {
            return new CatalogueParentIndexResult(CatalogueParentIndexStatus.SourcePodcastStillExists);
        }

        // Enrich-only Information is logged once under the lease (IndexWithinBudget) after enrichOnly is
        // recomputed on the live document, so an unchanged document does not double-log in App Insights.

        var expensivePass = !indexingContext.SkipExpensiveYouTubeQueries || !indexingContext.SkipExpensiveSpotifyQueries;
        var catchUp = new AudioCatchUpReport();
        var run = await IndexWithinBudget(kind, parent, reload,
            (context, live, liveEnrichOnly) => index(live, context, liveEnrichOnly, catchUp),
            indexingContext,
            expensivePass,
            new BudgetPlan(_budget.OnDemandBudget, _budget.OnDemandAbandonGrace, _budget.OnDemandAbandonDrain),
            ParentIndexingLock.SourceOnDemand);
        // Prefer the under-lease enrichOnly (recomputed from the live document); fall back to the pre-lease
        // decision only when the run never reached that recompute (deleted / already-running / etc.).
        var effectiveEnrichOnly = run.EnrichOnly ?? enrichOnly;
        return run.Status switch
        {
            ParentIndexRunStatus.AlreadyRunning =>
                new CatalogueParentIndexResult(CatalogueParentIndexStatus.AlreadyRunning),
            ParentIndexRunStatus.TimedOut =>
                new CatalogueParentIndexResult(CatalogueParentIndexStatus.TimedOut),
            // Deleted or removed after the pre-lease checks (#1402): nothing was indexed, so never answer Indexed
            // (the API would then push a vanished parent to search). Removed matches the pre-lease answer.
            ParentIndexRunStatus.ParentDeleted =>
                new CatalogueParentIndexResult(CatalogueParentIndexStatus.NotFound),
            ParentIndexRunStatus.ParentRemoved =>
                new CatalogueParentIndexResult(
                    CatalogueParentIndexStatus.NotIndexable,
                    NotIndexableReason: CatalogueParentNotIndexableReason.Removed),
            ParentIndexRunStatus.NotAutoIndexed =>
                new CatalogueParentIndexResult(
                    CatalogueParentIndexStatus.NotIndexable,
                    NotIndexableReason: CatalogueParentNotIndexableReason.NotAutoIndexed),
            ParentIndexRunStatus.SourcePodcastStillExists =>
                new CatalogueParentIndexResult(CatalogueParentIndexStatus.SourcePodcastStillExists),
            // A catch-up that threw, was cut off by its budget or had Spotify skipped / rate-limited did not finish
            // its lookups, so saving nothing does not mean nothing could be filled: that is retryable (EnrichFailed).
            _ when effectiveEnrichOnly && run.Changed is not { Count: > 0 } && catchUp.Incomplete =>
                new CatalogueParentIndexResult(CatalogueParentIndexStatus.EnrichFailed, EnrichOnly: true),
            _ when effectiveEnrichOnly && run.Changed is not { Count: > 0 } =>
                new CatalogueParentIndexResult(CatalogueParentIndexStatus.NothingToEnrich, EnrichOnly: true),
            _ => new CatalogueParentIndexResult(
                CatalogueParentIndexStatus.Indexed, run.Changed, EnrichOnly: effectiveEnrichOnly)
        };
    }

    /// <summary>
    /// Runs one parent's index under its time budget and a per-parent indexing lease. The hourly pass uses
    /// <see cref="HourlyPlan"/>; an on-demand index passes its own, always-bounded plan.
    /// </summary>
    private async Task<ParentIndexRun> IndexWithinBudget<TParent>(
        string kind,
        TParent parent,
        Func<Guid, Task<TParent?>> reload,
        Func<IndexingContext, TParent, bool, Task<IReadOnlyList<Playable>>> index,
        IndexingContext indexingContext,
        bool expensivePass,
        BudgetPlan? plan = null,
        string source = ParentIndexingLock.SourceHourly) where TParent : Publisher
    {
        plan ??= HourlyPlan(expensivePass);
        var budget = plan.Budget;
        var stageLog = new PodcastIndexingStageLog(parent.Id, parent.Name, logger, timeProvider, _stageLogOptions);
        Task<IReadOnlyList<Playable>>? updateTask = null;
        // Register the budget timer before any await so fake-time advances in tests are not lost.
        using var budgetCts = budget.HasValue
            ? new CancellationTokenSource(budget.Value, timeProvider)
            : new CancellationTokenSource();
        // Acquire synchronously so fake-time budget tests can Advance after IndexWithinBudget starts and still
        // hit WaitAsync (an await here would let Advances land before the timeout is registered).
        var lease = ParentIndexingLease.TryStart(
            indexingLockStore,
            timeProvider,
            parent.Id,
            IndexingLockStaleAfter,
            IndexingLockHeartbeatInterval,
            source,
            logger).GetAwaiter().GetResult();
        if (lease is null)
        {
            logger.LogWarning(
                AlreadyRunningMessagePrefix +
                " kind='{Kind}' parent-id='{ParentId}' parent-name='{ParentName}' source='{Source}'.",
                kind, parent.Id, parent.Name, source);
            return ParentIndexRun.AlreadyRunning();
        }

        try
        {
            // DELETE / curator edits can finish between the caller's read and this lease (#1402 / #1566).
            // Re-read under the lease and re-evaluate IsIndexable / enrichOnly / SourcePodcastStillExists on that
            // document so we never index under a stale pre-lease decision or into a vanished partition.
            var live = await reload(parent.Id);
            if (live is null || (live.IsRemoved() && !live.IsIndexRemoved()))
            {
                var deleted = live is null;
                logger.LogWarning(
                    "Catalogue parent indexing: kind='{Kind}' parent-id='{ParentId}' parent-name='{ParentName}' was {Reason} after the indexing lease was taken; skipping.",
                    kind, parent.Id, parent.Name, deleted ? "deleted" : "removed");
                return deleted ? ParentIndexRun.ParentDeleted() : ParentIndexRun.ParentRemoved();
            }

            if (live is NewsShow liveShow)
            {
                var owningOrganisation = await newsOrganisationRepository.GetNewsOrganisation(liveShow.NewsOrganisationId);
                if (owningOrganisation is null || owningOrganisation.IsRemoved())
                {
                    logger.LogWarning(
                        "Catalogue parent indexing: kind='{Kind}' parent-id='{ParentId}' parent-name='{ParentName}' owning organisation '{OrgId}' was removed or missing after the indexing lease was taken; skipping.",
                        kind, live.Id, live.Name, liveShow.NewsOrganisationId);
                    return ParentIndexRun.ParentRemoved();
                }
            }

            if (await SourcePodcastStillExists(kind, live))
            {
                return ParentIndexRun.SourcePodcastStillExistsResult();
            }

            var enrichOnly = !IsIndexable(live);
            if (source == ParentIndexingLock.SourceHourly && enrichOnly)
            {
                logger.LogInformation(
                    "Catalogue parent indexing: kind='{Kind}' parent-id='{ParentId}' parent-name='{ParentName}' is no longer auto-indexed under the lease; skipping hourly pass.",
                    kind, parent.Id, parent.Name);
                return ParentIndexRun.SkippedNotAutoIndexed();
            }

            if (source == ParentIndexingLock.SourceOnDemand && enrichOnly && !HasAudioCatalogueId(live))
            {
                logger.LogWarning(
                    "On-demand index: catalogue parent kind='{Kind}' id='{ParentId}' name='{ParentName}' is not auto-indexed under the lease and has no Spotify or Apple id to enrich from.",
                    kind, parent.Id, parent.Name);
                return ParentIndexRun.NotAutoIndexed();
            }

            if (source == ParentIndexingLock.SourceOnDemand && enrichOnly)
            {
                logger.LogInformation(
                    "On-demand index: catalogue parent kind='{Kind}' id='{ParentId}' name='{ParentName}' is not auto-indexed under the lease; running an enrich-only pass (Spotify / Apple links only).",
                    kind, parent.Id, parent.Name);
            }

            stageLog.Stage("start", $"catalogue-parent-kind={kind}");
            var parentContext = indexingContext.ForPodcastUpdate();
            // The run scope (budget token + stage log) belongs to this parent only: the update captures it when it
            // starts, and leaving the block restores the loop's scope before the next parent.
            using (PodcastRunScope.Enter(new PodcastRunScope(budgetCts.Token, stageLog)))
            {
                updateTask = index(parentContext, live, enrichOnly);
            }

            var changed = budget.HasValue
                ? await updateTask.WaitAsync(budget.Value + plan.AbandonGrace, timeProvider)
                : await updateTask;

            stageLog.Stage("complete");
            budgetCutTracker.RecordCompleted(parent.Id);
            return ParentIndexRun.Completed(changed, enrichOnly);
        }
        catch (Exception ex) when (budgetCts.IsCancellationRequested &&
                                   ex is OperationCanceledException or TimeoutException)
        {
            // TimeoutException: the update ignored its cancelled token and was abandoned after the grace period.
            var abandoned = ex is TimeoutException;
            var consecutiveCuts = budgetCutTracker.RecordCut(parent.Id);
            logger.LogError(
                BudgetExceededMessagePrefix +
                " kind='{Kind}' parent-id='{ParentId}' parent-name='{ParentName}' stage='{Stage}' detail='{Detail}' elapsed-ms='{ElapsedMs}' budget-seconds='{BudgetSeconds}' expensive-pass='{ExpensivePass}' abandoned='{Abandoned}' consecutive-cuts='{ConsecutiveCuts}'. Continuing with the next parent.",
                kind, parent.Id, parent.Name, stageLog.CurrentStage, stageLog.CurrentStageDetail ?? string.Empty,
                stageLog.ElapsedMilliseconds, (int) budget!.Value.TotalSeconds, expensivePass, abandoned,
                consecutiveCuts);
            if (abandoned && updateTask != null)
            {
                ObserveAbandonedUpdate(updateTask, kind, parent, stageLog);
                await DrainAbandonedUpdate(updateTask, plan.AbandonDrain, kind, parent);
            }

            return ParentIndexRun.TimedOut();
        }
        finally
        {
            // Release even when abandoning: the update's cancelled token stops further Cosmos writes.
            await lease.DisposeAsync();
        }
    }

    private enum ParentIndexRunStatus
    {
        Completed,
        TimedOut,
        AlreadyRunning,

        /// <summary>Hard-deleted between the caller's read and the lease (#1402); nothing was indexed.</summary>
        ParentDeleted,

        /// <summary>Flagged removed between the caller's read and the lease (#1402); nothing was indexed.</summary>
        ParentRemoved,

        /// <summary>
        /// Hourly: live document is no longer auto-indexed under the lease (#1566). On-demand uses
        /// <see cref="NotAutoIndexed"/> when there is also no audio catalogue id.
        /// </summary>
        SkippedNotAutoIndexed,

        /// <summary>On-demand: not auto-indexed under the lease and no Spotify/Apple id to enrich (#1566).</summary>
        NotAutoIndexed,

        /// <summary>Same-id podcast still indexed by the podcast pass under the lease (#1566).</summary>
        SourcePodcastStillExists
    }

    private sealed record ParentIndexRun(
        ParentIndexRunStatus Status,
        IReadOnlyList<Playable>? Changed = null,
        bool? EnrichOnly = null)
    {
        public static ParentIndexRun Completed(IReadOnlyList<Playable> changed, bool enrichOnly = false) =>
            new(ParentIndexRunStatus.Completed, changed, enrichOnly);

        public static ParentIndexRun TimedOut() => new(ParentIndexRunStatus.TimedOut);

        public static ParentIndexRun AlreadyRunning() => new(ParentIndexRunStatus.AlreadyRunning);

        public static ParentIndexRun ParentDeleted() => new(ParentIndexRunStatus.ParentDeleted);

        public static ParentIndexRun ParentRemoved() => new(ParentIndexRunStatus.ParentRemoved);

        public static ParentIndexRun SkippedNotAutoIndexed() => new(ParentIndexRunStatus.SkippedNotAutoIndexed);

        public static ParentIndexRun NotAutoIndexed() => new(ParentIndexRunStatus.NotAutoIndexed);

        public static ParentIndexRun SourcePodcastStillExistsResult() =>
            new(ParentIndexRunStatus.SourcePodcastStillExists);
    }

    /// <summary>
    /// An on-demand index runs inside the HTTP request's DI scope, which is disposed once the response is sent. Give an
    /// abandoned update a short, bounded time to stop (every Cosmos write re-checks the cancelled token) so it finishes
    /// while its scoped repositories, HTTP clients and the pass API cache are still alive. If it is still running after
    /// that, it may fail after the scope ends; that is logged, and the timed-out answer does not claim what was saved.
    /// </summary>
    private async Task DrainAbandonedUpdate(Task updateTask, TimeSpan drain, string kind, Publisher parent)
    {
        if (drain <= TimeSpan.Zero || updateTask.IsCompleted)
        {
            return;
        }

        await Task.WhenAny(updateTask, Task.Delay(drain, timeProvider));
        if (!updateTask.IsCompleted)
        {
            logger.LogWarning(
                AbandonedOutlivesRequestMessagePrefix +
                " kind='{Kind}' parent-id='{ParentId}' parent-name='{ParentName}' drain-seconds='{DrainSeconds}'. The abandoned update is still running after the on-demand drain and may fail once the request scope is disposed.",
                kind, parent.Id, parent.Name, (int) drain.TotalSeconds);
        }
    }

    private BudgetPlan HourlyPlan(bool expensivePass) =>
        new(_budget.BudgetFor(expensivePass), _budget.AbandonGrace, TimeSpan.Zero);

    /// <summary>A parent's time budget (null: none), the grace before abandoning, and the drain after abandoning.</summary>
    private sealed record BudgetPlan(TimeSpan? Budget, TimeSpan AbandonGrace, TimeSpan AbandonDrain);

    /// <summary>
    /// An abandoned update keeps running in the background. Observe it so a late outcome is logged instead of becoming an
    /// unobserved task exception. Its cancelled token stops it before any further Cosmos write.
    /// </summary>
    private void ObserveAbandonedUpdate(Task updateTask, string kind, Publisher parent, PodcastIndexingStageLog stageLog)
    {
        updateTask.ContinueWith(task =>
            {
                var error = task.Exception?.GetBaseException();
                logger.LogWarning(
                    AbandonedCompletedMessagePrefix +
                    " kind='{Kind}' parent-id='{ParentId}' parent-name='{ParentName}' status='{Status}' last-stage='{Stage}' elapsed-ms='{ElapsedMs}' error-type='{ErrorType}'",
                    kind, parent.Id, parent.Name, task.Status, stageLog.CurrentStage, stageLog.ElapsedMilliseconds,
                    error?.GetType().Name ?? string.Empty);
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>
    /// Kind transfer keeps the podcast id for the parent and deletes the podcast last. If a transfer stopped after the
    /// parent was written (search quota, verify, or the source changed mid-move), the podcast and the parent both exist
    /// and both are auto-indexed. Indexing the parent too would save each new video twice (an Episode on the podcast
    /// and a NewsReport / TvShowEpisode on the parent), and a re-run of the transfer would then hold both. The podcast stays
    /// the indexed source until the transfer finishes, so the parent is skipped (not a failure).
    /// A same-id podcast the podcast pass would not index (removed, or not auto-indexed) does not defer the parent:
    /// skipping then would leave nothing indexed.
    /// </summary>
    private async Task<bool> SourcePodcastStillExists(string kind, Publisher parent)
    {
        if (await podcastRepository.GetPodcast(parent.Id) is not { } podcast || !IsIndexedByPodcastPass(podcast))
        {
            return false;
        }

        logger.LogWarning(
            SourcePodcastExistsMessagePrefix +
            " kind='{Kind}' parent-id='{ParentId}' parent-name='{ParentName}'. The podcast with the same id still exists (kind transfer not finished); the podcast is indexed instead. Re-send the kind transfer to finish it.",
            kind, parent.Id, parent.Name);
        return true;
    }

    /// <summary>
    /// Whether the hourly podcast pass would index <paramref name="podcast"/>: selected by <c>IndexIdProvider</c>
    /// (not removed including null #1102, or removed-but-<c>IndexRemoved</c> #1606, and <c>IndexAllEpisodes</c> or a
    /// title regex) and then indexed by <c>PodcastsUpdater</c>. A whitespace-only regex is blank, as in
    /// <c>PodcastsUpdater</c> and <c>CatalogueIndexingSource.IsAutoIndexed</c>.
    /// <para>
    /// <c>Removed == null</c> counts as not removed. In C# a podcast without a <c>removed</c> property and one with a
    /// stored <c>"removed": null</c> both read as null, so they cannot be told apart here; the hourly query therefore
    /// selects both (<c>NOT IS_DEFINED OR = null OR = false</c>, #1102), so a podcast this check defers to is always one
    /// the podcast pass indexes. Treating null as removed would stop deferring for every half-moved podcast and bring
    /// back the double indexing this check prevents.
    /// </para>
    /// </summary>
    private static bool IsIndexedByPodcastPass(Podcast podcast) =>
        (podcast.Removed != true || podcast.IsIndexRemoved()) &&
        (podcast.IndexAllEpisodes || !string.IsNullOrWhiteSpace(podcast.EpisodeIncludeTitleRegex));

    private static bool IsIndexable(Publisher parent) =>
        (!parent.IsRemoved() || parent.IsIndexRemoved()) && IndexingOf(parent) is { IsAutoIndexed: true };

    /// <summary>Whether the parent has a Spotify show id or an Apple podcast id the audio catch-up can look up.</summary>
    private static bool HasAudioCatalogueId(Publisher parent) =>
        IndexingOf(parent) is { } indexing &&
        (!string.IsNullOrWhiteSpace(indexing.SpotifyId) || indexing.AppleId is > 0);

    private static CatalogueIndexingSource? IndexingOf(Publisher parent) => parent switch
    {
        TvShow show => show.Indexing,
        NewsOrganisation organisation => organisation.Indexing,
        NewsShow show => show.Indexing,
        _ => null
    };

    private async Task<IReadOnlyList<Playable>> IndexTvShow(
        TvShow show, IndexingContext context, bool enrichOnly = false, AudioCatchUpReport? catchUpReport = null)
    {
        var outcome = await IndexParent(
            show,
            show.Indexing!,
            (since, cancellationToken) => tvShowEpisodeRepository
                .GetByTvShowId(show.Id, PlayableCosmosFilters.ReleasedOnOrAfter<TvShowEpisode>(since))
                .ToListAsync(cancellationToken).AsTask(),
            (since, cancellationToken) => tvShowEpisodeRepository
                .GetByTvShowId(show.Id, PlayableCosmosFilters.HoldsSpotifyOrAppleLinkReleasedOnOrAfter<TvShowEpisode>(since))
                .ToListAsync(cancellationToken).AsTask(),
            (since, before, lookUpSpotify, lookUpApple, cancellationToken) => tvShowEpisodeRepository
                .GetByTvShowId(
                    show.Id,
                    PlayableCosmosFilters.MissingAudioLinkReleasedInHalfOpenRange<TvShowEpisode>(
                        since, before, lookUpSpotify, lookUpApple))
                .ToListAsync(cancellationToken).AsTask(),
            episode => CatalogueParentKindMapper.ToTvShowEpisode(episode, show),
            [],
            context,
            enrichOnly,
            catchUpReport);
        var cancellationToken = PodcastRunScope.Current.CancellationToken;
        if (outcome.ChangedPlayables.Count > 0)
        {
            PodcastRunScope.Current.ReportStage("save-playables", $"changed={outcome.ChangedPlayables.Count}");
            cancellationToken.ThrowIfCancellationRequested();
            await tvShowEpisodeRepository.Save(outcome.ChangedPlayables);
            await PromoteHeroes(show, outcome.HeroIds, cancellationToken);
        }

        if (!outcome.ParentPatch.IsEmpty)
        {
            PodcastRunScope.Current.ReportStage("patch-parent");
            cancellationToken.ThrowIfCancellationRequested();
            if (!await tvShowRepository.PatchIndexerState(show.Id, outcome.ParentPatch))
            {
                LogParentGone("TvShow", show);
            }
        }

        LogOutcome("TvShow", show, outcome);
        return outcome.ChangedPlayables;
    }

    private async Task<IReadOnlyList<Playable>> IndexNewsOrganisation(
        NewsOrganisation organisation, IndexingContext context, bool enrichOnly = false,
        AudioCatchUpReport? catchUpReport = null)
    {
        var outcome = await IndexParent(
            organisation,
            organisation.Indexing!,
            (since, cancellationToken) => newsReportRepository
                .GetByNewsOrganisationId(organisation.Id, PlayableCosmosFilters.ReleasedOnOrAfter<NewsReport>(since))
                .ToListAsync(cancellationToken).AsTask(),
            (since, cancellationToken) => newsReportRepository
                .GetByNewsOrganisationId(
                    organisation.Id, PlayableCosmosFilters.HoldsSpotifyOrAppleLinkReleasedOnOrAfter<NewsReport>(since))
                .ToListAsync(cancellationToken).AsTask(),
            (since, before, lookUpSpotify, lookUpApple, cancellationToken) => newsReportRepository
                .GetByNewsOrganisationId(
                    organisation.Id,
                    PlayableCosmosFilters.MissingAudioLinkReleasedInHalfOpenRange<NewsReport>(
                        since, before, lookUpSpotify, lookUpApple))
                .ToListAsync(cancellationToken).AsTask(),
            episode => CatalogueParentKindMapper.ToNewsReport(episode, organisation),
            enrichOnly ? [] : AdditionalYouTubeChannelSources(organisation),
            context,
            enrichOnly,
            catchUpReport);
        var cancellationToken = PodcastRunScope.Current.CancellationToken;
        if (outcome.ChangedPlayables.Count > 0)
        {
            PodcastRunScope.Current.ReportStage("save-playables", $"changed={outcome.ChangedPlayables.Count}");
            cancellationToken.ThrowIfCancellationRequested();
            await newsReportRepository.Save(outcome.ChangedPlayables);
            await PromoteHeroes(organisation, outcome.HeroIds, cancellationToken);
        }

        if (outcome.AdditionalYouTubeChannelFlagsChanged && organisation.AdditionalYouTubeChannels is { } channels)
        {
            // Before the parent patch, so /lastIndexed (written last there) still marks a fully written pass.
            PodcastRunScope.Current.ReportStage("patch-additional-youtube-channels");
            cancellationToken.ThrowIfCancellationRequested();
            if (!await newsOrganisationRepository.PatchAdditionalYouTubeChannelFlags(organisation.Id, channels))
            {
                LogParentGone("NewsOrganisation", organisation);
            }
        }

        if (!outcome.ParentPatch.IsEmpty)
        {
            PodcastRunScope.Current.ReportStage("patch-parent");
            cancellationToken.ThrowIfCancellationRequested();
            if (!await newsOrganisationRepository.PatchIndexerState(organisation.Id, outcome.ParentPatch))
            {
                LogParentGone("NewsOrganisation", organisation);
            }
        }

        LogOutcome("NewsOrganisation", organisation, outcome);
        return outcome.ChangedPlayables;
    }

    /// <summary>
    /// The hourly indexer pass for a <see cref="NewsShow"/> (#1616), mirroring <see cref="IndexNewsOrganisation"/>:
    /// the show's reports are those of its owning organisation carrying this show's id, discovered on the show's main
    /// channel plus its additional channels, and created via
    /// <see cref="CatalogueParentKindMapper.ToNewsReport(Episode, NewsShow)"/>. A show whose owning organisation is
    /// removed is not indexed (its reports stay unindexed until the organisation is restored).
    /// </summary>
    private async Task<IReadOnlyList<Playable>> IndexNewsShow(
        NewsShow show, IndexingContext context, bool enrichOnly = false,
        AudioCatchUpReport? catchUpReport = null)
    {
        var organisation = await newsOrganisationRepository.GetNewsOrganisation(show.NewsOrganisationId);
        if (organisation is null || organisation.IsRemoved())
        {
            logger.LogInformation(
                "Skipping news show index: news show '{ShowId}' '{ShowName}' owning organisation '{OrgId}' is gone or removed.",
                show.Id, show.Name, show.NewsOrganisationId);
            return [];
        }

        var outcome = await IndexParent(
            show,
            show.Indexing!,
            (since, cancellationToken) => newsReportRepository
                .GetByNewsOrganisationId(
                    show.NewsOrganisationId,
                    WithNewsShow(show.Id, PlayableCosmosFilters.ReleasedOnOrAfter<NewsReport>(since)))
                .ToListAsync(cancellationToken).AsTask(),
            (since, cancellationToken) => newsReportRepository
                .GetByNewsOrganisationId(
                    show.NewsOrganisationId,
                    WithNewsShow(show.Id,
                        PlayableCosmosFilters.HoldsSpotifyOrAppleLinkReleasedOnOrAfter<NewsReport>(since)))
                .ToListAsync(cancellationToken).AsTask(),
            (since, before, lookUpSpotify, lookUpApple, cancellationToken) => newsReportRepository
                .GetByNewsOrganisationId(
                    show.NewsOrganisationId,
                    WithNewsShow(show.Id,
                        PlayableCosmosFilters.MissingAudioLinkReleasedInHalfOpenRange<NewsReport>(
                            since, before, lookUpSpotify, lookUpApple)))
                .ToListAsync(cancellationToken).AsTask(),
            episode => CatalogueParentKindMapper.ToNewsReport(episode, show, organisation.Removed, organisation.Name),
            enrichOnly ? [] : AdditionalYouTubeChannelSources(show),
            context,
            enrichOnly,
            catchUpReport);
        var cancellationToken = PodcastRunScope.Current.CancellationToken;
        if (outcome.ChangedPlayables.Count > 0)
        {
            PodcastRunScope.Current.ReportStage("save-playables", $"changed={outcome.ChangedPlayables.Count}");
            cancellationToken.ThrowIfCancellationRequested();
            await newsReportRepository.Save(outcome.ChangedPlayables);
            await PromoteHeroes(show, outcome.HeroIds, cancellationToken);
        }

        if (outcome.AdditionalYouTubeChannelFlagsChanged && show.AdditionalYouTubeChannels is { } channels)
        {
            // Before the parent patch, so /lastIndexed (written last there) still marks a fully written pass.
            PodcastRunScope.Current.ReportStage("patch-additional-youtube-channels");
            cancellationToken.ThrowIfCancellationRequested();
            if (!await newsShowRepository.PatchAdditionalYouTubeChannelFlags(show.Id, channels))
            {
                LogParentGone("NewsShow", show);
            }
        }

        if (!outcome.ParentPatch.IsEmpty)
        {
            PodcastRunScope.Current.ReportStage("patch-parent");
            cancellationToken.ThrowIfCancellationRequested();
            if (!await newsShowRepository.PatchIndexerState(show.Id, outcome.ParentPatch))
            {
                LogParentGone("NewsShow", show);
            }
        }

        LogOutcome("NewsShow", show, outcome);
        return outcome.ChangedPlayables;
    }

    /// <summary>
    /// Appends the saved new playables of an <see cref="CatalogueIndexingSource.AlwaysPromoteAsHero"/> parent to the
    /// edge hero list. Best effort: the promoter logs and swallows its own failures, so indexing is not failed.
    /// </summary>
    private async Task PromoteHeroes(Publisher parent, IReadOnlyList<Guid> heroIds, CancellationToken cancellationToken)
    {
        if (heroIds.Count == 0)
        {
            return;
        }

        HeroAutoPromoteLogger.LogAttempt(heroLogger, EpisodeCreationSource.Indexer, parent.Id, heroIds);
        cancellationToken.ThrowIfCancellationRequested();
        await heroEpisodePromoter.PromoteAsync(heroIds, cancellationToken);
    }

    /// <summary>Added episodes eligible for auto-hero (flag on, not ignored / removed / term-filtered, in the week window).</summary>
    private List<Guid> SelectHeroIds(Podcast podcast, IEnumerable<Episode> addedEpisodes, ISet<Guid> filteredIds)
    {
        var heroIds = new List<Guid>();
        if (podcast.AlwaysPromoteAsHero != true)
        {
            return heroIds;
        }

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        foreach (var added in addedEpisodes)
        {
            var skipReason = filteredIds.Contains(added.Id)
                ? HeroAutoPromoteSkipReason.Removed
                : HeroAutoPromoteSelector.GetSkipReason(podcast, added, utcNow);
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
                        ? HeroAutoPromoteSelector.GetCutoff(utcNow)
                        : null,
                    episodeResult: "Created");
                continue;
            }

            heroIds.Add(added.Id);
        }

        return heroIds;
    }

    private void LogParentGone(string kind, Publisher parent)
    {
        logger.LogWarning(
            "Catalogue parent kind='{Kind}' id='{ParentId}' name='{ParentName}' was deleted during the index pass; indexer state not written.",
            kind, parent.Id, parent.Name);
    }

    private void LogOutcome<TPlayable>(string kind, Publisher parent, ParentIndexOutcome<TPlayable> outcome)
        where TPlayable : Playable
    {
        logger.LogInformation(
            "Catalogue parent indexed kind='{Kind}' id='{ParentId}' name='{ParentName}' added='{Added}' merged='{Merged}' enriched='{Enriched}' removed-by-terms='{Filtered}' succeeded='{Succeeded}'.",
            kind, parent.Id, parent.Name, outcome.Added, outcome.Merged, outcome.Enriched, outcome.Filtered,
            outcome.Succeeded);
    }

    private async Task<ParentIndexOutcome<TPlayable>> IndexParent<TPlayable>(
        Publisher parent,
        CatalogueIndexingSource source,
        Func<DateTime, CancellationToken, Task<List<TPlayable>>> loadPlayables,
        Func<DateTime, CancellationToken, Task<List<TPlayable>>> loadAudioLinkHolders,
        Func<DateTime, DateTime, bool, bool, CancellationToken, Task<List<TPlayable>>> loadOlderAudioGaps,
        Func<Episode, TPlayable> createPlayable,
        IReadOnlyList<AdditionalYouTubeChannelSource> additionalChannels,
        IndexingContext indexingContext,
        bool enrichOnly = false,
        AudioCatchUpReport? catchUpReport = null)
        where TPlayable : Playable
    {
        var passStarted = timeProvider.GetTimestamp();
        // CatalogueIndexingSource reads a legacy blank id/regex as null, so blank-to-null alone never counts as a
        // change the pass writes back (it would overwrite a curator edit saved mid-pass).
        var indexingBefore = CatalogueIndexingChanges.Snapshot(source);
        var youTubeIndexingHintsBefore = source.YouTubeIndexingHints?.Copy();
        var cancellationToken = PodcastRunScope.Current.CancellationToken;
        var lastIndexedBefore = parent.LastIndexed;
        var latestReleasedBefore = parent.LatestReleased;
        var podcast = source.ToTransientPodcast(parent);
        var youTubePublishingDelay = podcast.YouTubePublishingDelay();
        var releasedSince = indexingContext.ReleasedSince!.Value;
        if (podcast.ReleaseAuthority == Service.YouTube)
        {
            releasedSince += youTubePublishingDelay;
        }

        var repositoryReleasedSince = youTubePublishingDelay < TimeSpan.Zero
            ? releasedSince
            : releasedSince - youTubePublishingDelay;

        PodcastRunScope.Current.ReportStage("cosmos-read-playables");
        var stored = await loadPlayables(repositoryReleasedSince, cancellationToken);
        var storedById = stored.ToDictionary(x => x.Id);
        var existing = stored.Select(x => ToEpisode(x, podcast)).ToList();

        var initialSkipSpotify = indexingContext.SkipSpotifyUrlResolving;
        var initialSkipYouTube = indexingContext.SkipYouTubeUrlResolving;
        var expensivePass = !indexingContext.SkipExpensiveYouTubeQueries || !indexingContext.SkipExpensiveSpotifyQueries;
        IList<Episode> newEpisodes = [];
        var discoveredAdditional = new AdditionalYouTubeChannelsDiscovery(newEpisodes, false);
        EpisodeMergeResult merge;
        if (enrichOnly)
        {
            // Enrich-only (#1400): a parent that is not auto-indexed is never discovered, merged or term-filtered;
            // only the Spotify / Apple catch-up below runs on the stored window.
            PodcastRunScope.Current.ReportStage("enrich-only", $"stored-in-window={stored.Count}");
            merge = EpisodeMergeResult.Empty;
        }
        else
        {
            PodcastRunScope.Current.ReportStage("discover-episodes", $"stored-in-window={stored.Count}");
            newEpisodes = await episodeProvider.GetEpisodes(podcast, existing, indexingContext);
            cancellationToken.ThrowIfCancellationRequested();
            discoveredAdditional = await DiscoverAdditionalYouTubeChannels(
                parent, additionalChannels, existing, newEpisodes, indexingContext, cancellationToken);
            newEpisodes = discoveredAdditional.Episodes;
            ApplyMinimumDuration(podcast, newEpisodes, indexingContext);

            PodcastRunScope.Current.ReportStage("merge", $"discovered={newEpisodes.Count}");
            merge = episodeMerger.MergeEpisodes(podcast, existing, newEpisodes);
        }

        PodcastRunScope.Current.ReportStage("sibling-podcast-check", $"added={merge.AddedEpisodes.Count}");
        var addedEpisodes = await ExcludeSiblingPodcastVideos(
            parent, podcast.YouTubeChannelId, podcast.YouTubePlaylistId, merge.AddedEpisodes, repositoryReleasedSince,
            cancellationToken);
        foreach (var additionalChannel in additionalChannels.Select(x => x.Channel))
        {
            addedEpisodes = await ExcludeSiblingPodcastVideos(
                parent, additionalChannel.YouTubeChannelId, additionalChannel.YouTubePlaylistId, addedEpisodes,
                repositoryReleasedSince, cancellationToken);
        }

        if (podcast.HasIgnoreAllEpisodes())
        {
            foreach (var added in addedEpisodes)
            {
                added.Ignored = true;
            }
        }

        // IndexRemoved keeps a Removed parent in hourly Index; new playables stay Removed by default (#1606).
        if (podcast.IsIndexRemoved())
        {
            foreach (var added in addedEpisodes)
            {
                added.Removed = true;
            }
        }

        // The bypass check reads the skip flags as discovery left them: a Spotify rate limit hit by the optional
        // catch-up below must not stop lastIndexed moving for a pass whose discovery completed.
        var discoverySkipSpotify = indexingContext.SkipSpotifyUrlResolving;
        var discoverySkipYouTube = indexingContext.SkipYouTubeUrlResolving;
        var inScope = existing.Concat(addedEpisodes).ToList();
        PodcastRunScope.Current.ReportStage("enrich-audio-services", $"in-window={inScope.Count}");
        // The provider already used this clone with the flow the batch passed in. Catch-up is the Index flow
        // (newest pages, no title search), the same entry point as PodcastUpdater, on the clone IndexWithinBudget
        // made so this pass's provider lookup is unchanged.
        EpisodeLookupUseCases.ForIndex(indexingContext);
        var enrichedIds = await EnrichMissingAudioServices(
            parent,
            podcast,
            inScope,
            (since, ct) => LoadAudioLinkHolders(loadAudioLinkHolders, since, podcast, ct),
            async (since, before, lookUpSpotify, lookUpApple, ct) =>
            {
                var older = await loadOlderAudioGaps(since, before, lookUpSpotify, lookUpApple, ct);
                return older.Select(x => ToEpisode(x, podcast)).ToList();
            },
            repositoryReleasedSince,
            CatchUpDeadline(passStarted, expensivePass),
            indexingContext,
            catchUpReport);
        cancellationToken.ThrowIfCancellationRequested();

        PodcastRunScope.Current.ReportStage("filter", $"added={addedEpisodes.Count} enriched={enrichedIds.Count}");
        var filtered = enrichOnly
            ? new FilterResult([])
            : podcastFilter.Filter(
                podcast, inScope, (await eliminationTermsProviderInstance.GetAsync()).GetEliminationTerms().Terms);

        var changed = new Dictionary<Guid, TPlayable>();
        foreach (var (merged, _) in merge.MergedEpisodes)
        {
            if (storedById.TryGetValue(merged.Id, out var target))
            {
                ApplyMerged(merged, target);
                changed[target.Id] = target;
            }
        }

        var existingById = existing.ToDictionary(x => x.Id);
        foreach (var enrichedId in enrichedIds)
        {
            if (storedById.TryGetValue(enrichedId, out var target) && existingById.TryGetValue(enrichedId, out var enriched))
            {
                ApplyEnrichedServices(enriched, target);
                changed[target.Id] = target;
            }
        }

        foreach (var filteredEpisode in filtered.FilteredEpisodes)
        {
            if (storedById.TryGetValue(filteredEpisode.Episode.Id, out var target))
            {
                target.Removed = true;
                changed[target.Id] = target;
            }
        }

        foreach (var added in addedEpisodes)
        {
            changed[added.Id] = createPlayable(added);
        }

        if (!enrichOnly)
        {
            // Enrich-only leaves indexing as stored: discovery did not run, so nothing it owns has moved.
            source.CaptureFrom(podcast);
        }

        if (merge.FailedEpisodes.Any() && !Equals(youTubeIndexingHintsBefore, source.YouTubeIndexingHints))
        {
            // Same rule as PodcastUpdater: a failed merge keeps the previous hints, so the next pass offers the
            // failed episode again instead of the patch moving the watermark and count past it.
            logger.LogInformation(
                "YouTubeIndexingHints kept previous hints: parent-id='{ParentId}' failed-episodes='{FailedEpisodes}'.",
                parent.Id, merge.FailedEpisodes.Count());
            source.YouTubeIndexingHints = youTubeIndexingHintsBefore;
        }

        // An additional channel is a YouTube-only source, so a pass that skipped YouTube did not discover it.
        var bypassed = initialSkipSpotify != discoverySkipSpotify ||
                       initialSkipYouTube != discoverySkipYouTube ||
                       podcast.IsScheduledYouTubeDiscoveryBypassed(indexingContext) ||
                       (additionalChannels.Count > 0 && initialSkipYouTube);
        var succeeded = !bypassed && !merge.FailedEpisodes.Any();
        if (succeeded && !enrichOnly)
        {
            parent.LastIndexed = timeProvider.GetUtcNow().UtcDateTime;
        }

        var newest = addedEpisodes.Select(x => (DateTime?)x.ReleaseUtc)
            .Concat(merge.MergedEpisodes.Select(x => (DateTime?)x.Existing.ReleaseUtc))
            .Max();
        if (newest.HasValue && (parent.LatestReleased == null || newest > parent.LatestReleased))
        {
            parent.LatestReleased = newest;
        }

        // Write back only what this pass moved (and only the Indexer-owned fields), so a curator edit saved
        // mid-pass is not overwritten by this pass's snapshot of the parent.
        var parentPatch = new CatalogueParentIndexerPatch(
            parent.LastIndexed != lastIndexedBefore ? parent.LastIndexed : null,
            parent.LatestReleased != latestReleasedBefore ? parent.LatestReleased : null,
            source,
            CatalogueIndexingChanges.ChangedSince(indexingBefore, source));
        return new ParentIndexOutcome<TPlayable>(
            [.. changed.Values],
            parentPatch,
            addedEpisodes.Count,
            merge.MergedEpisodes.Count,
            enrichedIds.Count,
            filtered.FilteredEpisodes.Count,
            succeeded,
            SelectHeroIds(
                podcast,
                addedEpisodes,
                filtered.FilteredEpisodes.Select(x => x.Episode.Id).ToHashSet()),
            discoveredAdditional.FlagsChanged);
    }

    /// <summary>Most catch-up candidates looked up in one parent pass (newest first).</summary>
    public const int AudioCatchUpMaxCandidatesPerPass = 5;

    /// <summary>Share of the parent's pass budget after which the catch-up stops looking up further candidates.</summary>
    public const double AudioCatchUpBudgetShare = 0.5;

    /// <summary>Stable log prefix for the per-parent Spotify / Apple catch-up summary line.</summary>
    public const string AudioCatchUpMessagePrefix = "IndexerCatalogueAudioCatchUp";

    /// <summary>Only items released this recently are looked up (older ones had their chances on earlier passes).</summary>
    public static readonly TimeSpan AudioCatchUpRecency = TimeSpan.FromDays(7);

    /// <summary>
    /// Items with a known length below this are not looked up: a short clip of a report is not the podcast episode, and
    /// skipping it keeps it from claiming the full episode's link. An unknown (zero) length is still looked up.
    /// </summary>
    public static readonly TimeSpan AudioCatchUpMinimumLength = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How far before the oldest candidate the link holders are read. The enrichers only match a Spotify / Apple
    /// episode released within days of the item, so a holder released earlier than this cannot hold a link a candidate
    /// could be given, and reading the parent's whole history every pass would cost RUs for nothing.
    /// </summary>
    public static readonly TimeSpan AudioCatchUpHolderLookback = TimeSpan.FromDays(30);

    private long? CatchUpDeadline(long passStarted, bool expensivePass)
    {
        if (_budget.BudgetFor(expensivePass) is not { } budget)
        {
            return null;
        }

        var share = budget * AudioCatchUpBudgetShare;
        return passStarted + (long)(share.TotalSeconds * timeProvider.TimestampFrequency);
    }

    private static async Task<List<Episode>> LoadAudioLinkHolders<TPlayable>(
        Func<DateTime, CancellationToken, Task<List<TPlayable>>> loadAudioLinkHolders,
        DateTime since,
        Podcast podcast,
        CancellationToken cancellationToken)
        where TPlayable : Playable
    {
        var holders = await loadAudioLinkHolders(since, cancellationToken);
        return holders.Select(x => ToEpisode(x, podcast)).ToList();
    }

    /// <summary>
    /// Offers recent in-window playables that lack a Spotify or Apple link to the podcast enrichers, within the limits
    /// in the class doc. Removed items are skipped, and a service is only looked up when the parent has that show /
    /// podcast id, so a parent without one costs no API call. Each enricher works on a copy of the item; only the
    /// copy's services and ids are copied back. Returns the ids of the items that gained a Spotify or Apple link.
    /// A lookup that throws (other than the pass being cancelled) is logged and the catch-up stops; the pass goes on.
    /// </summary>
    private async Task<HashSet<Guid>> EnrichMissingAudioServices(
        Publisher parent,
        Podcast podcast,
        IReadOnlyList<Episode> inWindow,
        Func<DateTime, CancellationToken, Task<List<Episode>>> loadHolders,
        Func<DateTime, DateTime, bool, bool, CancellationToken, Task<List<Episode>>> loadOlderAudioGaps,
        DateTime repositoryReleasedSince,
        long? softDeadline,
        IndexingContext indexingContext,
        AudioCatchUpReport? report = null)
    {
        var enriched = new HashSet<Guid>();
        var lookUpSpotify = !string.IsNullOrWhiteSpace(podcast.SpotifyId);
        var lookUpApple = podcast.AppleId is > 0;
        if (!lookUpSpotify && !lookUpApple)
        {
            return enriched;
        }

        var cancellationToken = PodcastRunScope.Current.CancellationToken;
        var recentSince = timeProvider.GetUtcNow().UtcDateTime - AudioCatchUpRecency;
        var missing = inWindow
            .Where(x => !x.Removed &&
                        ((lookUpSpotify && MissingSpotify(x)) || (lookUpApple && MissingApple(x))))
            .ToList();
        var recent = missing.Where(x => x.ReleaseUtc >= recentSince).ToList();
        var skippedOld = missing.Count - recent.Count;
        var longEnough = recent
            .Where(x => x.Length <= TimeSpan.Zero || x.Length >= AudioCatchUpMinimumLength)
            .ToList();
        var skippedShort = recent.Count - longEnough.Count;
        // Newest first picks which items this pass looks up. A shorter item stays out of a service while a
        // strictly longer same-title item still lacks that service and is not in this capped set. That longer
        // item may sit outside the recency window, outside the newest few, or older than this pass's release
        // cutoff while still inside a same-title acceptance window the matcher could honour (catalogue parents:
        // same UTC day, #1161). When both are in the set, longest first lets the full item claim the link first.
        var capped = longEnough
            .OrderByDescending(x => x.ReleaseUtc)
            .Take(AudioCatchUpMaxCandidatesPerPass)
            .ToList();
        var skippedByCap = longEnough.Count - capped.Count;
        var cappedIds = capped.Select(x => x.Id).ToHashSet();
        var stillMissing = new List<Episode>(missing);
        List<Episode> candidates = [];
        var skippedShorter = 0;
        var holderCount = 0;
        var olderGaps = 0;
        var lookedUp = 0;
        var skippedByBudget = 0;
        var skippedSpotify = 0;
        string? failure = null;
        if (longEnough.Count > 0)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Hourly passes cut the provider read at about two days. One half-open release + missing-audio
                // read brings in older gaps used for longer-same-title holder decisions; they are not lookup
                // candidates. The read still spans YouTubeAuthorityToAudioReleaseConsiderationThreshold before
                // the oldest capped probe so those holder rows are visible; catalogue same-title linking itself
                // is same-day only (#1161). Stops before the pass window so in-window items are not re-read.
                var acceptanceSince = capped.Min(x => x.ReleaseUtc)
                    - EpisodeReleaseTolerance.YouTubeAuthorityToAudioReleaseConsiderationThreshold;
                if (repositoryReleasedSince > acceptanceSince)
                {
                    var knownIds = inWindow.Select(x => x.Id).ToHashSet();
                    var older = await loadOlderAudioGaps(
                        acceptanceSince, repositoryReleasedSince, lookUpSpotify, lookUpApple, cancellationToken);
                    var added = older.Where(episode =>
                        !knownIds.Contains(episode.Id) &&
                        !episode.Removed &&
                        ((lookUpSpotify && MissingSpotify(episode)) || (lookUpApple && MissingApple(episode))))
                        .ToList();
                    olderGaps = added.Count;
                    stillMissing.AddRange(added);
                }

                bool OfferSpotify(Episode episode) =>
                    lookUpSpotify &&
                    MissingSpotify(episode) &&
                    !DeferredBehindLongerSameTitle(episode, stillMissing, cappedIds, MissingSpotify);
                bool OfferApple(Episode episode) =>
                    lookUpApple &&
                    MissingApple(episode) &&
                    !DeferredBehindLongerSameTitle(episode, stillMissing, cappedIds, MissingApple);
                candidates = capped
                    .Where(episode => OfferSpotify(episode) || OfferApple(episode))
                    .OrderByDescending(x => x.Length)
                    .ThenBy(x => x.ReleaseUtc)
                    .ToList();
                skippedShorter = capped.Count - candidates.Count;
                if (candidates.Count > 0)
                {
                    var holdersSince = candidates.Min(x => x.ReleaseUtc) - AudioCatchUpHolderLookback;
                    var inWindowIds = inWindow.Select(x => x.Id).ToHashSet();
                    var holders = (await loadHolders(holdersSince, cancellationToken))
                        .Where(x => !inWindowIds.Contains(x.Id))
                        .ToList();
                    holderCount = holders.Count;
                    // In-window instances come first and win: they carry this pass's merges and earlier catch-up links.
                    IReadOnlyList<Episode> requestEpisodes = [.. inWindow, .. holders]; // pragma: allowlist secret
                    foreach (var episode in candidates)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (softDeadline is { } deadline && timeProvider.GetTimestamp() >= deadline)
                        {
                            skippedByBudget = candidates.Count - lookedUp;
                            break;
                        }

                        lookedUp++;
                        var (gainedLink, spotifySkipped) = await EnrichCandidate(
                            podcast,
                            requestEpisodes, // pragma: allowlist secret
                            episode,
                            OfferSpotify(episode),
                            OfferApple(episode),
                            indexingContext);
                        if (spotifySkipped)
                        {
                            skippedSpotify++;
                        }

                        if (gainedLink)
                        {
                            enriched.Add(episode.Id);
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                failure = ex.GetType().Name;
                logger.LogWarning(ex,
                    "{Prefix} failed parent-id='{ParentId}' name='{ParentName}'; the pass continues without it.",
                    AudioCatchUpMessagePrefix, parent.Id, parent.Name);
            }
        }

        logger.LogInformation(
            "{Prefix} parent-id='{ParentId}' name='{ParentName}' missing='{Missing}' candidates='{Candidates}' looked-up='{LookedUp}' enriched='{Enriched}' holders='{Holders}' older-gaps='{OlderGaps}' skipped-old='{SkippedOld}' skipped-short='{SkippedShort}' skipped-shorter='{SkippedShorter}' skipped-by-cap='{SkippedByCap}' skipped-by-budget='{SkippedByBudget}' skipped-spotify='{SkippedSpotify}' failure='{Failure}'.",
            AudioCatchUpMessagePrefix, parent.Id, parent.Name, missing.Count, candidates.Count, lookedUp, enriched.Count,
            holderCount, olderGaps, skippedOld, skippedShort, skippedShorter, skippedByCap, skippedByBudget,
            skippedSpotify, failure);
        if (report is not null)
        {
            report.Incomplete = failure is not null || skippedByBudget > 0 || skippedSpotify > 0;
        }

        return enriched;
    }

    /// <summary>
    /// Runs the Spotify then Apple enricher on a copy of <paramref name="episode"/> and copies back only the services
    /// and ids, so a release or description refinement by the enrichers never reaches the item (or a merge applied to
    /// it later in the pass). Spotify is not called once the pass has hit a Spotify rate limit. SpotifySkipped is
    /// true when Spotify was wanted but skipped for that, or the lookup itself hit the rate limit, so the lookup did not
    /// complete.
    /// </summary>
    private async Task<(bool Enriched, bool SpotifySkipped)> EnrichCandidate(
        Podcast podcast,
        IReadOnlyList<Episode> requestEpisodes,
        Episode episode,
        bool lookUpSpotify,
        bool lookUpApple,
        IndexingContext indexingContext)
    {
        var probe = CopyForEnrichment(episode);
        var enrichmentContext = new EnrichmentContext();
        var request = new EnrichmentRequest(podcast, requestEpisodes, probe);
        var spotifySkipped = false;
        if (lookUpSpotify && MissingSpotify(probe))
        {
            if (indexingContext.SkipSpotifyUrlResolving)
            {
                spotifySkipped = true;
            }
            else
            {
                await spotifyEpisodeEnricher.Enrich(request, indexingContext, enrichmentContext);
                spotifySkipped = indexingContext.SkipSpotifyUrlResolving && !enrichmentContext.SpotifyUrlUpdated;
            }
        }

        if (lookUpApple && MissingApple(probe))
        {
            PodcastRunScope.Current.CancellationToken.ThrowIfCancellationRequested();
            await appleEpisodeEnricher.Enrich(request, indexingContext, enrichmentContext);
        }

        // Only a new service link is written back; a release-only refinement is not worth a playable write.
        if (!enrichmentContext.SpotifyUrlUpdated && !enrichmentContext.AppleUrlUpdated)
        {
            return (false, spotifySkipped);
        }

        episode.Services = CopyServices(probe.Services);
        episode.Ids = probe.Ids is null ? null : CopyIds(probe.Ids);
        return (true, spotifySkipped);
    }

    /// <summary>The fields the enrichers read, on a separate instance so their writes stay off the in-pass item.</summary>
    internal static Episode CopyForEnrichment(Episode episode)
    {
        var copy = new Episode
        {
            Id = episode.Id,
            PodcastId = episode.PodcastId,
            PodcastName = episode.PodcastName,
            Title = episode.Title,
            Description = episode.Description,
            Length = episode.Length,
            Explicit = episode.Explicit,
            Removed = episode.Removed,
            Ignored = episode.Ignored,
            Posted = episode.Posted,
            OldTweeted = episode.OldTweeted,
            TweetPost = episode.TweetPost,
            TweetSkipReason = episode.TweetSkipReason,
            Language = episode.Language,
            Subjects = [.. episode.Subjects],
            RemovedSubjects = [.. episode.RemovedSubjects],
            SearchTerms = episode.SearchTerms,
            HashTag = episode.HashTag,
            Services = CopyServices(episode.Services),
            Ids = episode.Ids is null ? null : CopyIds(episode.Ids)
        };
        copy.SetRelease(episode.Release);
        return copy;
    }

    private static Dictionary<string, ServiceLink>? CopyServices(Dictionary<string, ServiceLink>? services) =>
        ServiceLinkMap.CloneWithoutNulls(services);

    private static EpisodeIds CopyIds(EpisodeIds ids) =>
        new() { Spotify = ids.Spotify, Apple = ids.Apple, YouTube = ids.YouTube };

    /// <summary>
    /// True when <paramref name="episode"/> lacks <paramref name="lacksService"/> and a strictly longer same-title
    /// item in <paramref name="stillMissing"/> also lacks it and is not in this pass's capped set. That list is the
    /// in-window gaps plus older gaps from the half-open missing-audio read
    /// (<c>[acceptance, repositoryReleasedSince)</c>).
    /// The shorter item must not be offered
    /// that service: the matcher returns the first same-title row before it scores duration, so the shorter item
    /// would take the link the longer item still needs.
    /// </summary>
    private static bool DeferredBehindLongerSameTitle(
        Episode episode,
        IReadOnlyList<Episode> stillMissing,
        HashSet<Guid> cappedIds,
        Func<Episode, bool> lacksService)
    {
        if (!lacksService(episode))
        {
            return false;
        }

        foreach (var longer in stillMissing)
        {
            if (longer.Id == episode.Id ||
                longer.Length <= episode.Length ||
                cappedIds.Contains(longer.Id) ||
                !lacksService(longer) ||
                !SameTitle(longer, episode))
            {
                continue;
            }

            return true;
        }

        return false;
    }

    /// <summary>
    /// Same equals-or-contains title predicate as
    /// <see cref="EpisodePlatformMatcher.FindCatalogueMatchByLength"/>'s first branch.
    /// </summary>
    private static bool SameTitle(Episode left, Episode right) =>
        EpisodeTitleMatch.EqualsOrContains(left.Title, right.Title);

    private static bool MissingSpotify(Episode episode) =>
        EpisodeServicePresence.TryGetUrl(episode, ServiceKeys.Spotify) == null ||
        string.IsNullOrWhiteSpace(EpisodeServicePresence.SpotifyEpisodeId(episode));

    private static bool MissingApple(Episode episode) =>
        EpisodeServicePresence.TryGetUrl(episode, ServiceKeys.Apple) == null ||
        EpisodeServicePresence.AppleEpisodeId(episode) is null or 0;

    /// <summary>Stable log prefix for one additional YouTube channel's discovery line (#1370).</summary>
    public const string AdditionalYouTubeChannelMessagePrefix = "IndexerCatalogueAdditionalYouTubeChannel";

    /// <summary>
    /// A news organisation's additional YouTube channels to discover this pass (#1370), without its main channel, each
    /// with the transient podcast <see cref="NewsOrganisation.ToTransientPodcastForAdditionalYouTubeChannel"/> builds.
    /// Only a news organisation has these; a TV show is indexed on its main channel alone.
    /// </summary>
    private static IReadOnlyList<AdditionalYouTubeChannelSource> AdditionalYouTubeChannelSources(
        NewsOrganisation organisation) =>
        (organisation.AdditionalYouTubeChannels ?? [])
        .Where(channel => !string.Equals(
            channel.YouTubeChannelId, organisation.Indexing?.YouTubeChannelId, StringComparison.Ordinal))
        .Select(channel => new AdditionalYouTubeChannelSource(
            channel, organisation.ToTransientPodcastForAdditionalYouTubeChannel(channel.YouTubeChannelId)))
        .ToList();

    /// <summary>
    /// A news show's additional YouTube channels to discover this pass (#1616), without its main channel, each with
    /// the transient podcast <see cref="NewsShow.ToTransientPodcastForAdditionalYouTubeChannel"/> builds.
    /// </summary>
    private static IReadOnlyList<AdditionalYouTubeChannelSource> AdditionalYouTubeChannelSources(
        NewsShow show) =>
        (show.AdditionalYouTubeChannels ?? [])
        .Where(channel => !string.Equals(
            channel.YouTubeChannelId, show.Indexing?.YouTubeChannelId, StringComparison.Ordinal))
        .Select(channel => new AdditionalYouTubeChannelSource(
            channel, show.ToTransientPodcastForAdditionalYouTubeChannel(channel.YouTubeChannelId)))
        .ToList();

    /// <summary>
    /// Multi-channel news organisations (#1370): after the main discovery, each additional channel is discovered, as a
    /// whole channel or through its own optional playlist, by the same <see cref="IEpisodeProvider"/> on that channel's
    /// transient podcast. Its videos join this pass's discovered list, so the merge, duration, sibling-podcast and
    /// elimination rules, the save and the hero promotion are the ones the main channel gets. A video already
    /// discovered this pass is not added twice. The channel's own indexer flags (<c>youTubeChannelSearchForbidden</c>,
    /// <c>youTubePlaylistQueryIsExpensive</c>) are copied back onto its entry after its discovery, and
    /// <see cref="AdditionalYouTubeChannelsDiscovery.FlagsChanged"/> tells the caller to persist them (the main channel's
    /// flags are captured from the main transient podcast as before). A pass that skips YouTube skips these channels too.
    /// </summary>
    private async Task<AdditionalYouTubeChannelsDiscovery> DiscoverAdditionalYouTubeChannels(
        Publisher parent,
        IReadOnlyList<AdditionalYouTubeChannelSource> additionalChannels,
        IReadOnlyList<Episode> existing,
        IList<Episode> discovered,
        IndexingContext indexingContext,
        CancellationToken cancellationToken)
    {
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
        foreach (var (channel, transient) in additionalChannels)
        {
            var channelId = channel.YouTubeChannelId;
            cancellationToken.ThrowIfCancellationRequested();
            if (indexingContext.SkipYouTubeUrlResolving)
            {
                break;
            }

            PodcastRunScope.Current.ReportStage("discover-additional-youtube-channel", $"channel={channelId}");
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
                "{Prefix} parent-id='{ParentId}' name='{ParentName}' channel='{ChannelId}' playlist='{PlaylistId}' discovered='{Discovered}' added='{Added}'.",
                AdditionalYouTubeChannelMessagePrefix, parent.Id, parent.Name, channelId,
                channel.YouTubePlaylistId ?? string.Empty, found.Count, added);
            flagsChanged |= CaptureAdditionalChannelFlags(parent, channel, transient);
        }

        return new AdditionalYouTubeChannelsDiscovery(combined, flagsChanged);
    }

    /// <summary>
    /// Copies the flags the provider set on an additional channel's transient podcast back onto that channel's entry
    /// (the indexer-owned per-channel state). True when a flag moved: the organisation's
    /// <c>additionalYouTubeChannels</c> is then patched, guarded so a curator edit of the channels saved mid-pass is
    /// never overwritten.
    /// </summary>
    private bool CaptureAdditionalChannelFlags(Publisher parent, AdditionalYouTubeChannel channel, Podcast transient)
    {
        if (channel.YouTubeChannelSearchForbidden == transient.YouTubeChannelSearchForbidden &&
            channel.YouTubePlaylistQueryIsExpensive == transient.YouTubePlaylistQueryIsExpensive)
        {
            return false;
        }

        logger.LogInformation(
            "{Prefix} parent-id='{ParentId}' name='{ParentName}' channel='{ChannelId}' youtube-channel-search-forbidden='{SearchForbidden}' youtube-playlist-query-is-expensive='{PlaylistExpensive}'; stored for this channel.",
            AdditionalYouTubeChannelMessagePrefix, parent.Id, parent.Name, channel.YouTubeChannelId,
            transient.YouTubeChannelSearchForbidden, transient.YouTubePlaylistQueryIsExpensive);
        channel.YouTubeChannelSearchForbidden = transient.YouTubeChannelSearchForbidden;
        channel.YouTubePlaylistQueryIsExpensive = transient.YouTubePlaylistQueryIsExpensive;
        return true;
    }

    /// <summary>
    /// A parent indexing a whole YouTube channel can share it with podcasts scoped to one playlist of that
    /// channel (e.g. a news outlet and one of its shows). A video those podcasts already hold as an episode is
    /// theirs, so it is not also saved as a NewsReport / TvShowEpisode. Only stored episodes are checked: a
    /// video the podcast has not indexed yet can still be taken by the parent first (see PR notes). Run once for
    /// the main channel and once for each additional channel with its own playlist (#1370); a playlist-scoped channel is
    /// skipped here as the main channel is.
    /// </summary>
    private async Task<List<Episode>> ExcludeSiblingPodcastVideos(
        Publisher parent,
        string? channelId,
        string? playlistId,
        IList<Episode> added,
        DateTime releasedSince,
        CancellationToken cancellationToken)
    {
        var addedYouTubeIds = added
            .Select(EpisodeServicePresence.YouTubeEpisodeId)
            .Where(id => id != null)
            .ToHashSet();
        if (string.IsNullOrWhiteSpace(channelId) || !string.IsNullOrWhiteSpace(playlistId) ||
            addedYouTubeIds.Count == 0)
        {
            return [.. added];
        }

        // Main or additionalYouTubeChannels with a playlist on *this* channel (#1615) — never main playlist alone.
        var siblings = (await podcastRepository
                .GetAllBy(PodcastCosmosFilters.HoldsYouTubeChannel(channelId))
                .ToListAsync(cancellationToken))
            .Where(p => !string.IsNullOrWhiteSpace(CatalogueParentYouTubeChannels.Of(p).PlaylistIdOn(channelId)))
            .ToList();
        if (siblings.Count == 0)
        {
            return [.. added];
        }

        var held = new HashSet<string>();
        foreach (var sibling in siblings)
        {
            await foreach (var episode in episodeRepository.GetByPodcastId(
                               sibling.Id, EpisodeCosmosFilters.ReleasedOnOrAfter(releasedSince))
                               .WithCancellation(cancellationToken))
            {
                if (EpisodeServicePresence.YouTubeEpisodeId(episode) is { } id && addedYouTubeIds.Contains(id))
                {
                    held.Add(id);
                }
            }
        }

        if (held.Count == 0)
        {
            return [.. added];
        }

        logger.LogInformation(
            "Catalogue parent '{ParentName}' ({ParentId}): skipped {Count} video(s) already held by playlist-scoped podcast(s) {PodcastIds} on channel '{ChannelId}'.",
            parent.Name, parent.Id, held.Count, string.Join(", ", siblings.Select(x => x.Id)), channelId);
        return added.Where(x => EpisodeServicePresence.YouTubeEpisodeId(x) is not { } id || !held.Contains(id)).ToList();
    }

    private void ApplyMinimumDuration(Podcast podcast, IList<Episode> newEpisodes, IndexingContext indexingContext)
    {
        var bypassGlobalShortCheck = podcast.BypassShortEpisodeChecking == true;
        var enforceMinimumDuration = podcast.MinimumDuration.HasValue || !bypassGlobalShortCheck;
        if (!enforceMinimumDuration)
        {
            return;
        }

        var threshold = podcast.MinimumDuration ?? _postingCriteria.MinimumDuration;
        foreach (var newEpisode in newEpisodes)
        {
            newEpisode.Ignored = newEpisode.Length < threshold;
        }

        if (indexingContext.SkipShortEpisodes || podcast.MinimumDuration.HasValue)
        {
            foreach (var shortEpisode in newEpisodes.Where(x => x.Ignored).ToList())
            {
                newEpisodes.Remove(shortEpisode);
            }
        }
    }

    /// <summary>
    /// ANDs <paramref name="filter"/> with <c>report.NewsShowId == showId</c> into one Cosmos-translatable
    /// predicate (the filter's parameter is re-bound to the outer one). Used so a show pass loads only its own
    /// reports out of the shared organisation partition.
    /// </summary>
    internal static Expression<Func<NewsReport, bool>> WithNewsShow(
        Guid showId, Expression<Func<NewsReport, bool>> filter)
    {
        var parameter = Expression.Parameter(typeof(NewsReport), "report");
        var showPredicate = Expression.Lambda<Func<NewsReport, bool>>(
            Expression.Equal(
                Expression.Property(parameter, nameof(NewsReport.NewsShowId)),
                Expression.Constant(showId, typeof(Guid?))),
            parameter);
        var rebound = new ParameterRebinder(filter.Parameters[0], parameter).Visit(filter.Body)!;
        return Expression.Lambda<Func<NewsReport, bool>>(
            Expression.AndAlso(showPredicate.Body, rebound), parameter);
    }

    private sealed class ParameterRebinder(ParameterExpression from, ParameterExpression to)
        : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) =>
            node == from ? to : base.VisitParameter(node);
    }

    /// <summary>Episode view of a stored playable, for the podcast merger and filters.</summary>
    internal static Episode ToEpisode(Playable playable, Podcast podcast)
    {
        var episode = new Episode
        {
            Id = playable.Id,
            Created = playable.Created,
            PodcastId = podcast.Id,
            PodcastName = podcast.Name,
            Title = playable.Title,
            Description = playable.Description,
            Length = playable.Length,
            Explicit = playable.Explicit,
            Posted = playable.Posted,
            OldTweeted = playable.OldTweeted,
            TweetPost = playable.TweetPost,
            TweetSkipReason = playable.TweetSkipReason,
            Ignored = playable.Ignored,
            Removed = playable.Removed,
            Language = playable.Language,
            Subjects = [.. playable.Subjects],
            RemovedSubjects = [.. playable.RemovedSubjects],
            SearchTerms = playable.SearchTerms,
            HashTag = playable.HashTag,
            Services = ServiceLinkMap.CloneWithoutNulls(playable.Services)
        };
        episode.SetRelease(playable.Release);
        episode.Ids = IdsFromServices(playable.Services);
        return episode;
    }

    /// <summary>Spotify / Apple / YouTube ids parsed from <c>services</c> URLs (playables store no provider ids).</summary>
    internal static EpisodeIds? IdsFromServices(IReadOnlyDictionary<string, ServiceLink>? services)
    {
        if (services is null || services.Count == 0)
        {
            return null;
        }

        var ids = new EpisodeIds();
        if (services.TryGetValue(ServiceKeys.Spotify, out var spotify) && spotify?.Url is not null)
        {
            var spotifyId = SpotifyIdResolver.GetEpisodeId(spotify.Url);
            ids.Spotify = string.IsNullOrWhiteSpace(spotifyId) ? null : spotifyId;
        }

        if (services.TryGetValue(ServiceKeys.Apple, out var apple) && apple?.Url is not null)
        {
            ids.Apple = AppleIdResolver.GetEpisodeId(apple.Url);
        }

        if (services.TryGetValue(ServiceKeys.YouTube, out var youTube) && youTube?.Url is not null)
        {
            ids.YouTube = YouTubeIdResolver.Extract(youTube.Url);
        }

        return ids.IsEmpty ? null : ids;
    }

    private static void ApplyMerged(Episode merged, Playable target)
    {
        target.Title = merged.Title;
        target.Description = merged.Description;
        target.Length = merged.Length;
        target.Explicit = merged.Explicit;
        // #2024: a year-only release is a curator's statement that the day is unknown; an upload time must not fill it.
        if (target.Release?.Precision != CatalogueReleasePrecision.Year)
        {
            target.SetRelease(merged.Release);
        }

        target.Services = ServiceLinkMap.CloneWithoutNulls(merged.Services);
        if (target is ICatalogueYouTubeItem catalogueYouTube)
        {
            // Keep the compact id the search pull reads (c.youTubeId) in step with services.youtube.url.
            // Url wins; a missing or unparseable url never clears an existing id.
            EpisodeServicePresence.SyncCatalogueYouTubeIdFromUrl(catalogueYouTube);
        }
    }

    /// <summary>
    /// Copies only the service links an enricher added (curator title, description, release and length stay as
    /// stored), keeping <c>youTubeId</c> in step as <see cref="ApplyMerged"/> does.
    /// </summary>
    private static void ApplyEnrichedServices(Episode enriched, Playable target)
    {
        target.Services = ServiceLinkMap.CloneWithoutNulls(enriched.Services);
        if (target is ICatalogueYouTubeItem catalogueYouTube)
        {
            EpisodeServicePresence.SyncCatalogueYouTubeIdFromUrl(catalogueYouTube);
        }
    }

    /// <summary>
    /// Filled by the audio catch-up for an on-demand enrich-only pass (#1400): <see cref="Incomplete"/> when a lookup
    /// threw, the soft budget stopped it, or Spotify was skipped / rate-limited, so not every candidate was looked up.
    /// </summary>
    private sealed class AudioCatchUpReport
    {
        public bool Incomplete { get; set; }
    }

    private sealed record ParentIndexOutcome<TPlayable>(
        IReadOnlyList<TPlayable> ChangedPlayables,
        CatalogueParentIndexerPatch ParentPatch,
        int Added,
        int Merged,
        int Enriched,
        int Filtered,
        bool Succeeded,
        IReadOnlyList<Guid> HeroIds,
        bool AdditionalYouTubeChannelFlagsChanged)
        where TPlayable : Playable;

    /// <summary>One of a news organisation's additional YouTube channels and the transient podcast it is discovered on.</summary>
    private sealed record AdditionalYouTubeChannelSource(AdditionalYouTubeChannel Channel, Podcast Transient);

    /// <summary>The pass's discovered episodes after the additional channels, and whether any channel's flags moved.</summary>
    private sealed record AdditionalYouTubeChannelsDiscovery(IList<Episode> Episodes, bool FlagsChanged);
}
