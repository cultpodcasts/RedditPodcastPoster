using System.Diagnostics;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Azure;
using Azure.Diagnostics;
using Indexer.Models;
using Indexer.Services;
using RedditPodcastPoster.Configuration.Options;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Abstractions.Updaters;
using RedditPodcastPoster.PodcastServices.YouTube.Quota;
using RedditPodcastPoster.Persistence.Diagnostics;

namespace Indexer.Activities;

public class Indexer(
    IPodcastsUpdater podcastsUpdater,
    ICatalogueParentsUpdater catalogueParentsUpdater,
    IActivityMarshaller activityMarshaller,
    IIndexingStrategy indexingStrategy,
    IActivityOptionsProvider activityOptionsProvider,
    IOptions<IndexerOptions> indexerOptions,
    IMemoryProbeOrchestrator memoryProbeOrchestrator,
    IYouTubeQuotaUsageTracker youTubeQuotaUsageTracker,
    ILogger<Indexer> logger)
{
    private readonly IndexerOptions _indexerOptions = indexerOptions.Value;
    private readonly IMemoryProbeOrchestrator _memoryProbeOrchestrator = memoryProbeOrchestrator;

    [Function(nameof(Indexer))]
    public async Task<IndexerContext> Run(
        [ActivityTrigger] IndexerContextWrapper indexerContextWrapper,
        FunctionContext functionContext)
    {
        var memoryProbe = _memoryProbeOrchestrator.Start(nameof(Indexer));
        ActivityStatus initiatedStatus = ActivityStatus.Unknown;
        ActivityStatus completedStatus = ActivityStatus.Unknown;
        var idsToIndexCount = 0;
        var updateMs = 0L;

        logger.LogInformation(
            "{nameofIndexer} initiated. task-activity-context-instance-id: '{contextInstanceId}'. Pass: {indexerContextWrapperPass}.",
            nameof(Indexer), functionContext.InvocationId, indexerContextWrapper.Pass);
        var indexerContext = indexerContextWrapper.IndexerContext;
        using var writes = PlayableWriteProbe.Begin(nameof(Indexer), logger);

        if (indexerContext.IndexIds == null)
        {
            throw new ArgumentException("IndexIds must be provided.");
        }

        if (indexerContext.IndexerPassOperationIds == null)
        {
            throw new ArgumentException("IndexerPassOperationIds must be provided.");
        }

        var passes = indexerContext.IndexerPassOperationIds.Length;
        if (indexerContextWrapper.Pass < 1 || indexerContextWrapper.Pass > passes)
        {
            throw new ArgumentException($"Pass must be between 1 and {passes}.");
        }

        logger.LogInformation("Pre: {indexerContext} {indexerOptions}", indexerContext.ToString(),
            _indexerOptions.ToString());
        // Use the orchestration-frozen ScheduleUtc — never wall clock — so a late activity after
        // the hour rolls still gets the pass plan the orchestration selected.
        var passPlan = indexingStrategy.GetPassPlan(
            indexerContextWrapper.ScheduleUtc, indexerContextWrapper.Pass);
        var youTubeEnabledThisPass = passPlan.ResolveYouTube;
        var indexingContext = _indexerOptions.ToIndexingContext() with
        {
            IndexSpotify = passPlan.IndexSpotify,
            SkipSpotifyUrlResolving = false,
            SkipYouTubeUrlResolving = !youTubeEnabledThisPass,
            SkipExpensiveYouTubeQueries = !passPlan.ExpensiveYouTube,
            SkipExpensiveSpotifyQueries = !passPlan.ExpensiveSpotify,
            SkipPodcastDiscovery = true,
            // Only the hourly indexer may read large playlists from the uploads head; every other caller full-walks.
            UseYouTubeIndexingHints = true
        };

        logger.LogInformation(
            "Indexer pass {Pass} indexing-context: {IndexingContext}",
            indexerContextWrapper.Pass, indexingContext.ToString());

        logger.LogInformation("Post: {indexerContext}", indexerContext.ToString());

        if (!activityOptionsProvider.RunIndex(out var reason))
        {
            logger.LogWarning("{class} activity disabled. Reason: '{reason}'.", nameof(Indexer), reason);
            return indexerContext with
            {
                Success = true,
                SkipYouTubeUrlResolving = indexerContext.SkipYouTubeUrlResolving,
                YouTubeError = false,
                SkipSpotifyUrlResolving = indexingContext.SkipSpotifyUrlResolving,
                SpotifyError = false
            };
        }
        else
        {
            logger.LogInformation("{class} activity enabled. Reason: '{reason}'.", nameof(Indexer), reason);
        }

        var indexerOperationId = indexerContext.IndexerPassOperationIds[indexerContextWrapper.Pass - 1];
        var idsToIndex = indexerContext.IndexIds[indexerContextWrapper.Pass - 1];
        idsToIndexCount = idsToIndex.Length;

        logger.LogWarning(
            "IndexerPassStart instance-id='{InstanceId}' pass='{Pass}' operation-id='{OperationId}' podcast-count='{PodcastCount}' youtube-enabled-pass='{YouTubeEnabledPass}' skip-youtube='{SkipYouTube}' skip-expensive-youtube='{SkipExpensiveYouTube}' skip-expensive-spotify='{SkipExpensiveSpotify}' index-spotify='{IndexSpotify}'",
            functionContext.InvocationId,
            indexerContextWrapper.Pass,
            indexerOperationId,
            idsToIndexCount,
            youTubeEnabledThisPass,
            indexingContext.SkipYouTubeUrlResolving,
            indexingContext.SkipExpensiveYouTubeQueries,
            indexingContext.SkipExpensiveSpotifyQueries,
            indexingContext.IndexSpotify);

        if (youTubeEnabledThisPass)
        {
            try
            {
                await youTubeQuotaUsageTracker.EnsureHydratedAsync();
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to hydrate YouTube quota usage tracker at indexer pass start.");
            }
        }

        initiatedStatus = await activityMarshaller.Initiate(indexerOperationId, nameof(Indexer));

        if (initiatedStatus != ActivityStatus.Initiated)
        {
            if (initiatedStatus == ActivityStatus.Failed)
            {
                return indexerContext with
                {
                    YouTubeError = true,
                    SpotifyError = true,
                    Success = false
                };
            }

            if (indexerContext.DuplicateIndexerPassOperations == null)
            {
                indexerContext = indexerContext with { DuplicateIndexerPassOperations = new bool[passes] };
            }

            indexerContext.DuplicateIndexerPassOperations[indexerContextWrapper.Pass - 1] = true;
        }

        bool results = true;
        try
        {
            var updateStopwatch = Stopwatch.StartNew();
            try
            {
                results = await podcastsUpdater.UpdatePodcasts(idsToIndex, indexingContext);
            }
            catch (Exception ex)
            {
                logger.LogError(ex,
                    "Failure to execute {nameofIPodcastsUpdater}.{nameofIPodcastsUpdater.UpdatePodcasts}.",
                    nameof(IPodcastsUpdater), nameof(IPodcastsUpdater.UpdatePodcasts));
                results = false;
            }

            // Podcasts and TV/News parents fail independently: a podcast-batch exception must not skip the parents.
            var parentIdsToIndex = CatalogueParentIdsForPass(indexerContext, indexerContextWrapper.Pass);
            if (parentIdsToIndex.Length > 0)
            {
                try
                {
                    results &= await catalogueParentsUpdater.UpdateParents(parentIdsToIndex, indexingContext);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex,
                        "Failure to execute {nameofICatalogueParentsUpdater}.{nameofICatalogueParentsUpdater.UpdateParents}.",
                        nameof(ICatalogueParentsUpdater), nameof(ICatalogueParentsUpdater.UpdateParents));
                    results = false;
                }
            }

            updateStopwatch.Stop();
            updateMs = updateStopwatch.ElapsedMilliseconds;

            logger.LogWarning(
                "IndexerCostProbe.Update instance-id='{InstanceId}' pass='{Pass}' update-ms='{UpdateMs}'.",
                functionContext.InvocationId,
                indexerContextWrapper.Pass,
                updateMs);
        }
        finally
        {
            if (youTubeEnabledThisPass)
            {
                try
                {
                    await youTubeQuotaUsageTracker.FlushToCosmosAsync();
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Failure to flush YouTube quota usage to Cosmos.");
                }
            }

            try
            {
                completedStatus = await activityMarshaller.Complete(indexerOperationId, nameof(Indexer));

                if (completedStatus != ActivityStatus.Completed)
                {
                    logger.LogError("Failure to complete activity");
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failure to complete activity.");
            }
        }

        if (!results)
        {
            logger.LogWarning(
                "Indexer pass {Pass} completed with one or more podcast update failures. Continuing orchestration.",
                indexerContextWrapper.Pass);
        }

        var result = indexerContext with
        {
            Success = results,
            SkipYouTubeUrlResolving = indexingContext.SkipYouTubeUrlResolving,
            YouTubeError = youTubeEnabledThisPass && indexingContext.SkipYouTubeUrlResolving,
            SkipSpotifyUrlResolving = indexingContext.SkipSpotifyUrlResolving,
            SpotifyError = indexingContext.SkipSpotifyUrlResolving
        };

        memoryProbe.End(results);

        logger.LogWarning(
            "IndexerPassComplete instance-id='{InstanceId}' pass='{Pass}' operation-id='{OperationId}' podcast-count='{PodcastCount}' success='{Success}' skip-youtube='{SkipYouTube}' youtube-error='{YouTubeError}' skip-spotify='{SkipSpotify}' spotify-error='{SpotifyError}' update-ms='{UpdateMs}'",
            functionContext.InvocationId,
            indexerContextWrapper.Pass,
            indexerOperationId,
            idsToIndexCount,
            result.Success,
            result.SkipYouTubeUrlResolving,
            result.YouTubeError,
            result.SkipSpotifyUrlResolving,
            result.SpotifyError,
            updateMs);

        logger.LogInformation("{nameofRun} Completed. Pass: {indexerContextWrapperPass}. Result: {result}",
            nameof(Run), indexerContextWrapper.Pass, result);

        return result;
    }

    /// <summary>TvShow / NewsOrganisation ids for this pass; empty when the orchestration predates them.</summary>
    public static Guid[] CatalogueParentIdsForPass(IndexerContext indexerContext, int pass)
    {
        var batches = indexerContext.CatalogueParentIndexIds;
        if (batches is null || pass < 1 || pass > batches.Length)
        {
            return [];
        }

        return batches[pass - 1] ?? [];
    }
}
