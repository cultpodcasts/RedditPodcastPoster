using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Indexing.Models;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.People.Enrichers;
using RedditPodcastPoster.Persistence.Abstractions.Models;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.Abstractions.Updaters;
using RedditPodcastPoster.PodcastServices.Updaters;
using RedditPodcastPoster.Subjects.Enrichers;
using RedditPodcastPoster.Subjects.Factories;

namespace RedditPodcastPoster.Indexing.Services;

public class Indexer(
    IPodcastRepository podcastRepository,
    IEpisodeRepository episodeRepository,
    IPodcastUpdater podcastUpdater,
    ISubjectEnricher subjectEnricher,
    ISubjectEnrichmentOptionsFactory subjectEnrichmentOptionsFactory,
    IEpisodeGuestEnricher guestEnricher,
    IParentIndexingLockStore indexingLockStore,
    IIndexPreviewHandoffStore previewHandoffStore,
    IOptions<PodcastUpdateBudgetOptions> budgetOptions,
    TimeProvider timeProvider,
    ILogger<Indexer> logger
) : IIndexer
{
    /// <summary>Stable log prefix when on-demand indexing is cut by its time budget (App Insights keys off it).</summary>
    public const string BudgetExceededMessagePrefix = "IndexerOnDemandBudgetExceeded";

    /// <summary>Stable log prefix when an abandoned on-demand update finally finishes in the background.</summary>
    public const string AbandonedCompletedMessagePrefix = "IndexerOnDemandAbandonedCompleted";

    /// <summary>
    /// Stable log prefix when on-demand answers while its abandoned update is still running after the drain
    /// (the update may then fail once the request scope is disposed).
    /// </summary>
    public const string AbandonedOutlivesRequestMessagePrefix = "IndexerOnDemandAbandonedOutlivesRequest";

    /// <summary>
    /// Stable log prefix when a direct backlog confirm found no live preview hand-off (none was kept, it expired, or
    /// the read failed) and so discovers for itself — the slow path that can exceed the on-demand budget (#1656).
    /// </summary>
    public const string PreviewHandoffMissingMessagePrefix = "IndexerPreviewHandoffMissing";

    /// <summary>
    /// Stable log prefix when a confirm-of-preview found no live preview hand-off (expired, missing, or unreadable) and
    /// returned <see cref="IndexStatus.PreviewExpired"/> instead of running the slow full catalogue walk (#1656).
    /// </summary>
    public const string PreviewHandoffExpiredMessagePrefix = "IndexerPreviewHandoffExpired";

    /// <summary>Stable log prefix when a backlog preview could not keep its episodes for the confirm (#1656).</summary>
    public const string PreviewHandoffSaveFailedMessagePrefix = "IndexerPreviewHandoffSaveFailed";

    /// <summary>
    /// A marker with no heartbeat for this long belongs to an index that died.
    /// At least on-demand budget (<see cref="PodcastUpdateBudgetOptions.MaxOnDemandBudgetSeconds"/>) plus abandon
    /// grace and drain (~195s); five minutes covers that with margin.
    /// </summary>
    public static readonly TimeSpan IndexingLockStaleAfter = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How often the holder renews its marker while it works. Zero disables heartbeats: every holder must stay
    /// budget-capped under <see cref="IndexingLockStaleAfter"/> (on-demand ≤ ~195s with grace + drain; hourly uses
    /// <see cref="PodcastUpdateBudgetOptions.BudgetFor"/>). Heartbeats are not a substitute for that cap.
    /// </summary>
    public static readonly TimeSpan IndexingLockHeartbeatInterval = TimeSpan.Zero;

    /// <summary>Maximum time a best-effort preview hand-off save or delete may run before cancelling.</summary>
    public static readonly TimeSpan HandoffBestEffortTimeout = TimeSpan.FromSeconds(10);

    private readonly PodcastUpdateBudgetOptions _budget = budgetOptions.Value ?? new PodcastUpdateBudgetOptions();

    public async Task<IndexResponse> Index(string podcastName, IndexingContext indexingContext)
    {
        var (failure, podcastId) = await ResolvePodcastToIndex(podcastName);
        if (failure.HasValue)
        {
            return new IndexResponse(failure.Value);
        }

        return await Index(podcastId!.Value, indexingContext);
    }

    /// <summary>
    /// Dry run of <see cref="Index(string, IndexingContext)"/> (cultpodcasts/RedditPodcastPoster#1433): counts the
    /// episodes an index would add. Statuses mirror an index (<c>NotFound</c>, <c>NotPerformed</c> for a removed or
    /// not auto-indexed podcast, <c>TimedOut</c>) but there is no lease, so it is never <c>AlreadyRunning</c>.
    /// </summary>
    public async Task<IndexPreviewResponse> Preview(string podcastName, IndexingContext indexingContext)
    {
        var (failure, podcastId) = await ResolvePodcastToIndex(podcastName);
        if (failure.HasValue)
        {
            return new IndexPreviewResponse(failure.Value);
        }

        var podcast = await podcastRepository.GetPodcast(podcastId!.Value);
        if (podcast == null)
        {
            return new IndexPreviewResponse(IndexStatus.NotFound);
        }

        if (podcast.Removed == true && !podcast.IsIndexRemoved())
        {
            logger.LogWarning("Podcast '{PodcastName}' with id '{PodcastId}' is removed and will not be previewed.",
                podcast.Name,
                podcast.Id);
            return new IndexPreviewResponse(IndexStatus.NotPerformed);
        }

        var performAutoIndex = podcast.IndexAllEpisodes ||
                               !string.IsNullOrWhiteSpace(podcast.EpisodeIncludeTitleRegex);
        if (!performAutoIndex)
        {
            // An on-demand index of this podcast only enriches stored episodes; it adds none.
            return new IndexPreviewResponse(IndexStatus.NotPerformed);
        }

        // Same short-episode choice as Index: shorts are skipped unless the podcast bypasses the check.
        var previewContext = indexingContext with
        {
            SkipShortEpisodes = podcast.BypassShortEpisodeChecking != true
        };

        var budget = _budget.OnDemandBudget;
        Task<IndexPreviewResult>? previewTask = null;
        using var budgetCts = new CancellationTokenSource(budget, timeProvider);
        try
        {
            using (PodcastRunScope.Enter(new PodcastRunScope(budgetCts.Token)))
            {
                previewTask = podcastUpdater.Preview(podcast, previewContext);
            }

            var preview = await previewTask.WaitAsync(budget + _budget.OnDemandAbandonGrace, timeProvider);
            var handoffExpiresUtc = indexingContext.UseBacklogPreviewHandoff
                ? await KeepForConfirm(podcast, preview)
                : null;
            return new IndexPreviewResponse(IndexStatus.Performed, preview.NewEpisodeCount,
                preview.IgnoredEpisodeCount, handoffExpiresUtc);
        }
        catch (Exception ex) when (budgetCts.IsCancellationRequested &&
                                   ex is OperationCanceledException or TimeoutException)
        {
            var abandoned = ex is TimeoutException;
            logger.LogError(
                BudgetExceededMessagePrefix +
                " podcast-id='{PodcastId}' podcast-name='{PodcastName}' budget-seconds='{BudgetSeconds}' abandoned='{Abandoned}' dry-run='true'.",
                podcast.Id, podcast.Name, (int) budget.TotalSeconds, abandoned);
            if (abandoned && previewTask != null)
            {
                ObserveAbandonedUpdate(previewTask, podcast);
                await DrainAbandonedUpdate(previewTask, _budget.OnDemandAbandonDrain, podcast);
            }

            return new IndexPreviewResponse(IndexStatus.TimedOut);
        }
    }

    public async Task<IndexTargetResolution> ResolveTarget(string podcastName)
    {
        var (failure, podcastId) = await ResolvePodcastToIndex(podcastName);
        return new IndexTargetResolution(failure, podcastId);
    }

    /// <summary>Resolves the single podcast an on-demand index of this name acts on, or why it cannot.</summary>
    private async Task<(IndexStatus? Failure, Guid? PodcastId)> ResolvePodcastToIndex(string podcastName)
    {
        var podcasts = await FindPodcastsByName(podcastName);

        if (!podcasts.Any())
        {
            logger.LogWarning(
                "No podcast found for name '{PodcastName}'.", podcastName);
            return (IndexStatus.NotFound, null);
        }

        // Align with Index(Guid) / Preview: Removed+IndexRemoved still auto-indexes (#1606).
        var canIndex = podcasts.Where(x =>
            (!(x.Removed.HasValue && x.Removed.Value) || x.IsIndexRemoved()) &&
            (x.IndexAllEpisodes || !string.IsNullOrWhiteSpace(x.EpisodeIncludeTitleRegex))).ToArray();
        if (!canIndex.Any() || canIndex.Count() > 1)
        {
            if (podcasts.Count == 1 && !canIndex.Any())
            {
                canIndex = [podcasts.Single()];
            }
            else
            {
                return (IndexStatus.NotPerformed, null);
            }
        }

        return (null, canIndex.Single().Id);
    }

    public async Task<IndexResponse> Index(Guid podcastId, IndexingContext indexingContext, bool forceIndex = false)
    {
        var podcast = await podcastRepository.GetPodcast(podcastId);
        if (podcast == null)
        {
            return new IndexResponse(IndexStatus.NotFound);
        }

        if (podcast.Removed == true && !podcast.IsIndexRemoved())
        {
            logger.LogWarning("Podcast '{PodcastName}' with id '{PodcastId}' is removed and will not be indexed.",
                podcast.Name,
                podcast.Id);
            return new IndexResponse(IndexStatus.NotPerformed);
        }

        // Only include shorts when the podcast explicitly bypasses short-episode checking.
        // Unset (null) or false must skip shorts — do not use `!flag ?? false` (operator precedence).
        indexingContext = indexingContext with
        {
            SkipShortEpisodes = podcast.BypassShortEpisodeChecking != true
        };

        IndexStatus status;
        IndexedEpisode[]? updatedEpisodes = null;
        IndexPreviewHandoffSnapshot? previewHandoff = null;

        var performAutoIndex = podcast.IndexAllEpisodes ||
                               !string.IsNullOrWhiteSpace(podcast.EpisodeIncludeTitleRegex);
        var enrichOnly = false;
        if (!performAutoIndex)
        {
            var hasEpisodesToEnrich = await HasEpisodesAwaitingEnrichment(podcastId, indexingContext);
            if (hasEpisodesToEnrich)
            {
                enrichOnly = true;
            }
        }

        if (performAutoIndex || enrichOnly || forceIndex)
        {
            var lease = await ParentIndexingLease.TryStart(
                indexingLockStore,
                timeProvider,
                podcastId,
                IndexingLockStaleAfter,
                IndexingLockHeartbeatInterval,
                ParentIndexingLock.SourceOnDemand,
                logger);
            if (lease is null)
            {
                logger.LogWarning(
                    "IndexerParentIndexingAlreadyRunning podcast-id='{PodcastId}' podcast-name='{PodcastName}' source='{Source}'.",
                    podcastId, podcast.Name, ParentIndexingLock.SourceOnDemand);
                return new IndexResponse(IndexStatus.AlreadyRunning);
            }

            await using (lease)
            {
                logger.LogInformation("Indexing podcast '{podcastName}' with podcast-id '{podcastId}'.", podcast.Name,
                    podcastId);

                var budget = _budget.OnDemandBudget;
                Task<IndexPodcastResult>? updateTask = null;
                using var budgetCts = new CancellationTokenSource(budget, timeProvider);
                try
                {
                    // Copy so the update's bypass flags stay on this run; the budget token travels on the run scope.
                    var onDemandContext = indexingContext with { };
                    if (indexingContext.UseBacklogPreviewHandoff && !enrichOnly)
                    {
                        previewHandoff = await TakePreviewHandoff(
                            podcast,
                            indexingContext.RequireBacklogPreviewHandoff,
                            budgetCts.Token);
                        if (previewHandoff != null)
                        {
                            onDemandContext = onDemandContext with { PreviewedEpisodes = previewHandoff.Episodes };
                        }
                        else if (indexingContext.RequireBacklogPreviewHandoff)
                        {
                            return new IndexResponse(IndexStatus.PreviewExpired);
                        }
                    }

                    using (PodcastRunScope.Enter(new PodcastRunScope(budgetCts.Token)))
                    {
                        updateTask = podcastUpdater.Update(podcast, enrichOnly, onDemandContext);
                    }

                    var results = await updateTask.WaitAsync(budget + _budget.OnDemandAbandonGrace, timeProvider);

                    updatedEpisodes = results.MergeResult.AddedEpisodes
                        .Select(x =>
                            new IndexedEpisode(
                                x,
                                EpisodeServicePresence.HasUrl(x, ServiceKeys.Spotify),
                                EpisodeServicePresence.HasUrl(x, ServiceKeys.Apple),
                                EpisodeServicePresence.HasUrl(x, ServiceKeys.YouTube)))
                        .Concat(results.EnrichmentResult.UpdatedEpisodes.Select(x =>
                            new IndexedEpisode(
                                x.Episode,
                                x.EnrichmentContext.SpotifyUrlUpdated,
                                x.EnrichmentContext.AppleUrlUpdated,
                                x.EnrichmentContext.YouTubeUrlUpdated)))
                        // Elimination marks Removed in Cosmos; include those IDs so search push deletes them.
                        .Concat(results.FilterResult.FilteredEpisodes.Select(x =>
                            new IndexedEpisode(
                                x.Episode,
                                EpisodeServicePresence.HasUrl(x.Episode, ServiceKeys.Spotify),
                                EpisodeServicePresence.HasUrl(x.Episode, ServiceKeys.Apple),
                                EpisodeServicePresence.HasUrl(x.Episode, ServiceKeys.YouTube))))
                        .Distinct()
                        .ToArray();

                    var resultsMessage = results.ToString();
                    if (results.MergeResult.FailedEpisodes.Any() ||
                        (results.SpotifyBypassed && !onDemandContext.SkipSpotifyUrlResolving) ||
                        (results.YouTubeBypassed && !onDemandContext.SkipYouTubeUrlResolving))
                    {
                        logger.LogError(resultsMessage);
                    }
                    else
                    {
                        logger.LogInformation(resultsMessage);
                    }

                    foreach (var indexedEpisode in updatedEpisodes.Where(x => !x.Episode.IsRemoved()))
                    {
                        var subjectsResult = await subjectEnricher.EnrichSubjects(
                            indexedEpisode.Episode,
                            await subjectEnrichmentOptionsFactory.CreateAsync(podcast, indexedEpisode.Episode));

                        var guestsResult = await guestEnricher.EnrichGuests(indexedEpisode.Episode);

                        var result = updatedEpisodes.FirstOrDefault(x => x.Episode.Id == indexedEpisode.Episode.Id);
                        result?.Subjects = subjectsResult.Additions;

                        if (subjectsResult.Additions.Any() || subjectsResult.Removals.Any() ||
                            guestsResult.Additions.Any())
                        {
                            await episodeRepository.Save(indexedEpisode.Episode);
                        }
                    }

                    status = IndexStatus.Performed;
                    if (previewHandoff != null)
                    {
                        // One preview feeds one confirm. A later confirm walks (or follows a new preview).
                        await DiscardPreviewHandoff(podcast, previewHandoff.AttemptId);
                    }
                }
                catch (Exception ex) when (budgetCts.IsCancellationRequested &&
                                           ex is OperationCanceledException or TimeoutException)
                {
                    var abandoned = ex is TimeoutException;
                    logger.LogError(
                        BudgetExceededMessagePrefix +
                        " podcast-id='{PodcastId}' podcast-name='{PodcastName}' budget-seconds='{BudgetSeconds}' abandoned='{Abandoned}'.",
                        podcastId, podcast.Name, (int) budget.TotalSeconds, abandoned);
                    if (abandoned && updateTask != null)
                    {
                        ObserveAbandonedUpdate(updateTask, podcast);
                        await DrainAbandonedUpdate(updateTask, _budget.OnDemandAbandonDrain, podcast);
                    }

                    status = IndexStatus.TimedOut;
                }
            }
        }
        else
        {
            logger.LogWarning(
                "Podcast '{podcastName}' with id '{podcastId}' ignored. index-all-episodes '{podcastIndexAllEpisodes}', episode-include-title-regex: '{podcastEpisodeIncludeTitleRegex}'.",
                podcast.Name, podcast.Id, podcast.IndexAllEpisodes, podcast.EpisodeIncludeTitleRegex);

            status = IndexStatus.NotPerformed;
        }

        updatedEpisodes = Collapse(updatedEpisodes);

        return new IndexResponse(status, updatedEpisodes, previewHandoff != null && status == IndexStatus.Performed);
    }

    /// <summary>
    /// Keeps the episodes a backlog preview found so the confirm can save them without walking the catalogue again
    /// (#1656 / #1655). Best effort: a failure or slow write is bounded and logged, and never fails the count the
    /// curator asked for; the confirm falls back to discovering for itself.
    /// </summary>
    private async Task<DateTime?> KeepForConfirm(Podcast podcast, IndexPreviewResult preview)
    {
        if (preview.Episodes == null)
        {
            return null;
        }

        using var timeoutCts = new CancellationTokenSource(HandoffBestEffortTimeout, timeProvider);
        try
        {
            return await previewHandoffStore.Save(
                podcast.Id,
                preview.Episodes,
                preview.NewEpisodeCount,
                preview.IgnoredEpisodeCount,
                timeProvider.GetUtcNow().UtcDateTime,
                timeoutCts.Token);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                PreviewHandoffSaveFailedMessagePrefix +
                " podcast-id='{PodcastId}' podcast-name='{PodcastName}'. The confirm will discover for itself.",
                podcast.Id, podcast.Name);
            return null;
        }
    }

    /// <summary>
    /// The live preview hand-off for <paramref name="podcast"/>, or null (logged) when none is live. When
    /// <paramref name="requirePreview"/> is true, logs <see cref="PreviewHandoffExpiredMessagePrefix"/> so the caller
    /// returns <see cref="IndexStatus.PreviewExpired"/> instead of running the slow full catalogue walk.
    /// </summary>
    private async Task<IndexPreviewHandoffSnapshot?> TakePreviewHandoff(
        Podcast podcast,
        bool requirePreview,
        CancellationToken cancellationToken)
    {
        try
        {
            var handoff = await previewHandoffStore.TryGet(
                podcast.Id,
                timeProvider.GetUtcNow().UtcDateTime,
                cancellationToken);
            if (handoff != null)
            {
                return handoff;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to read the preview hand-off of podcast '{PodcastName}' with id '{PodcastId}'.",
                podcast.Name, podcast.Id);
        }

        if (requirePreview)
        {
            logger.LogWarning(
                PreviewHandoffExpiredMessagePrefix +
                " podcast-id='{PodcastId}' podcast-name='{PodcastName}'. The preview hand-off expired or is missing; refusing slow fallback walk so the curator can count again.",
                podcast.Id, podcast.Name);
        }
        else
        {
            logger.LogWarning(
                PreviewHandoffMissingMessagePrefix +
                " podcast-id='{PodcastId}' podcast-name='{PodcastName}'. No live preview; the confirm discovers for itself and may exceed the on-demand budget.",
                podcast.Id, podcast.Name);
        }

        return null;
    }

    private async Task DiscardPreviewHandoff(Podcast podcast, Guid expectedAttemptId)
    {
        using var timeoutCts = new CancellationTokenSource(HandoffBestEffortTimeout, timeProvider);
        try
        {
            await previewHandoffStore.Delete(podcast.Id, expectedAttemptId, timeoutCts.Token);
        }
        catch (Exception ex)
        {
            // It expires on its own; the index outcome stands.
            logger.LogWarning(ex, "Failed to discard the preview hand-off of podcast '{PodcastName}' with id '{PodcastId}'.",
                podcast.Name, podcast.Id);
        }
    }

    private async Task<List<Podcast>> FindPodcastsByName(string podcastName)
    {
        var podcasts = await podcastRepository.GetAllBy(x => x.Name == podcastName).ToListAsync();
        if (podcasts.Count == 0)
        {
            var lowerName = podcastName.ToLower();
            podcasts = await podcastRepository.GetAllBy(x => x.Name.ToLower() == lowerName).ToListAsync();
        }

        return podcasts;
    }

    private async Task<bool> HasEpisodesAwaitingEnrichment(Guid podcastId, IndexingContext indexingContext)
    {
        // Use IEpisodeRepository instead of legacy repository method
        var episodes = await episodeRepository.GetByPodcastId(podcastId)
            .Where(x => x.ReleaseSort >= indexingContext.ReleasedSince)
            .ToListAsync();

        return episodes.Any();
    }

    /// <summary>
    /// An on-demand index runs inside the HTTP request's DI scope. Give an abandoned update a short, bounded time to
    /// stop so it finishes while scoped repositories are still alive — then release the lease.
    /// </summary>
    private async Task DrainAbandonedUpdate(Task updateTask, TimeSpan drain, Podcast podcast)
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
                " podcast-id='{PodcastId}' podcast-name='{PodcastName}' drain-seconds='{DrainSeconds}'. The abandoned update is still running after the on-demand drain and may fail once the request scope is disposed.",
                podcast.Id, podcast.Name, (int) drain.TotalSeconds);
        }
    }

    private void ObserveAbandonedUpdate(Task updateTask, Podcast podcast)
    {
        updateTask.ContinueWith(task =>
            {
                var error = task.Exception?.GetBaseException();
                logger.LogWarning(
                    AbandonedCompletedMessagePrefix +
                    " podcast-id='{PodcastId}' podcast-name='{PodcastName}' status='{Status}' error-type='{ErrorType}'",
                    podcast.Id, podcast.Name, task.Status, error?.GetType().Name ?? string.Empty);
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static IndexedEpisode[]? Collapse(IndexedEpisode[]? episodes)
    {
        if (episodes == null)
        {
            return null;
        }

        var results = new List<IndexedEpisode>();
        var groupedEpisodes = episodes.GroupBy(x => x.Episode.Id);
        foreach (var groupedEpisode in groupedEpisodes)
        {
            var items = groupedEpisode.ToList();
            var result = new IndexedEpisode(
                items.First().Episode,
                items.Any(x => x.Spotify),
                items.Any(x => x.Apple),
                items.Any(x => x.YouTube));
            var subjects = items.SelectMany(x => x.Subjects).Distinct();
            result.Subjects = subjects.ToArray();
            results.Add(result);
        }

        return results.ToArray();
    }
}
