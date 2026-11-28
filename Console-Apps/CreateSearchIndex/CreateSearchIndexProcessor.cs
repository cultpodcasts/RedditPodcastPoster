using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Azure;
using Azure.Core.Serialization;
using Azure.Search.Documents;
using Azure.Search.Documents.Indexes;
using Azure.Search.Documents.Indexes.Models;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Extensions;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Configuration;
using RedditPodcastPoster.Search.Formatting;
using RedditPodcastPoster.Search.Indexing;
using RedditPodcastPoster.Search.Models;
using RedditPodcastPoster.Search.Services;
using RedditPodcastPoster.PodcastServices.Abstractions.Streaming;

namespace CreateSearchIndex;

public partial class CreateSearchIndexProcessor(
    SearchClient searchClient,
    SearchIndexClient searchIndexClient,
    SearchIndexerClient searchIndexerClient,
    ISearchIndexerService searchIndexerService,
    IRebuildFilmPush rebuildFilmPush,
    IOptions<CosmosDbSettings> cosmosDbSettings,
    ILogger<CreateSearchIndexProcessor> logger)
{
    /// <summary>
    /// Excludes an episode whose podcast is removed, stored as the retired <c>podcastRemoved</c> key.
    /// The GATE 1 wire rewrite moved that flag to <c>parentRemoved</c> and the corpus audit found no
    /// <c>podcastRemoved</c> keys left, but the retired GATE 1 wire-rewrite rollback wrote <c>podcastRemoved: true</c>
    /// back. The search pull SQL must never index a removed podcast's episodes in either wire state, so it keeps
    /// this guard even though <see cref="Playable.CosmosParentNotRemovedSql"/> reads <c>parentRemoved</c> only.
    /// </summary>
    internal const string LegacyPodcastNotRemovedSql =
        "(NOT IS_DEFINED(e.podcastRemoved) OR IS_NULL(e.podcastRemoved) OR e.podcastRemoved=false)";

    /// <summary>
    /// Episodes the search pull indexer may index: the podcast is not removed (<c>parentRemoved</c>, plus the
    /// <see cref="LegacyPodcastNotRemovedSql"/> guard), not unlisted (<c>parentUnlisted</c>, #1606), and the
    /// episode itself is not removed (<see cref="Playable.CosmosNotRemovedSql"/> — absent, null or false).
    /// </summary>
    internal const string ActiveEpisodesFilter =
        $"({Playable.CosmosParentNotRemovedSql} AND {LegacyPodcastNotRemovedSql} AND {Playable.CosmosParentNotUnlistedSql}) and {Playable.CosmosNotRemovedSql}";

    private static readonly Regex Whitespace = CreateWhitespaceRegex();
    private static readonly TimeSpan IndexAtMinutes = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan Frequency = TimeSpan.FromMinutes(30);
    private readonly CosmosDbSettings _cosmosDbSettings = cosmosDbSettings.Value;

    /// <summary>
    /// Runs the request. Returns <c>false</c> only when the planned film push after a teardown + run-indexer did not
    /// complete (failed, incomplete, or skipped because the rebuilt index is not the configured one), so the CLI can
    /// exit non-zero; everything else that goes wrong throws, as before.
    /// </summary>
    public async Task<bool> Process(CreateSearchIndexRequest request)
    {
        var plan = SearchIndexRebuildPlan.For(request);
        await EnsureSiblingQuotaFits(request, plan);
        if (request.TearDownIndex)
        {
            if (request.UpdateExisting)
            {
                throw new InvalidOperationException(
                    "Refusing --update-existing together with --teardown-index (that recreates the index).");
            }

            await TearDown(request, plan);
        }

        if (request.UpdateExisting)
        {
            await UpdateExistingIndexAndDataSource(request);
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(request.IndexName))
            {
                var existingIndex = await TryGetIndex(request.IndexName);
                if (existingIndex == null)
                {
                    var result = await CreateIndex(request);
                }
            }

            if (!string.IsNullOrWhiteSpace(request.DataSourceName))
            {
                var existingDataSource = await TryGetDataSource(request.DataSourceName);
                if (existingDataSource == null)
                {
                    var result = await CreateDataSource(request);
                }
            }

            if (!string.IsNullOrWhiteSpace(request.IndexerName) &&
                !string.IsNullOrWhiteSpace(request.DataSourceName) &&
                !string.IsNullOrWhiteSpace(request.IndexName))
            {
                var existingIndexer = await TryGetIndexer(request.IndexerName);
                if (existingIndexer == null)
                {
                    var result = await CreateIndexer(request);
                }
            }

        }

        if (plan.EnsureSiblings)
        {
            if (!request.AllPlayables)
            {
                logger.LogWarning(
                    "--teardown-index recreates the TvShowEpisode and NewsReport indexers too, because the deleted index held their documents.");
            }

            await EnsureSiblingPlayableIndexers(request);
        }

        if (plan.TearDownSiblings && !plan.PushFilms)
        {
            logger.LogWarning(
                "The recreated index has no film documents. The scheduled refresh pushes every film back within the hour (it detects the empty index); to restore them now, re-run with --run-indexer or run 'FilmSearchPusher --full'.");
        }

        if (plan.ResetSiblings)
        {
            // After EnsureSiblingPlayableIndexers, so every sibling exists before it is reset.
            foreach (var source in PlayableSearchSources.Siblings(_cosmosDbSettings, request.IndexName!))
            {
                await searchIndexerClient.ResetIndexerAsync(source.IndexerName);
                logger.LogInformation("Reset playable indexer '{IndexerName}' high-water mark.", source.IndexerName);
            }
        }

        if (request.RunIndexer)
        {
            await LogCosmosEpisodeCounts();
            var duplicates= await LogPotentialDuplicatePair();
            if (duplicates && !request.NotBreakOnDuplicates)
            {
                var message = "Potential duplicate episode pairs were found in Cosmos matching the indexer filter. Break-on-duplicates is enabled, so stopping the indexer run to prevent potential data issues. Please investigate and resolve duplicates before re-running.";
                var ex= new InvalidOperationException(message);
                logger.LogError(ex, message);
                throw ex;
            }
            await RunIndexerWithRetries(request, request.IndexerName);

            if (plan.RunSiblings)
            {
                foreach (var source in PlayableSearchSources.Siblings(_cosmosDbSettings, request.IndexName!))
                {
                    await RunIndexerWithRetries(request, source.IndexerName);
                }
            }

            return await PushFilmsIfPlanned(plan, request.IndexName);
        }

        return true;
    }

    /// <summary>
    /// The last step of a run-indexer, after the episode and sibling indexers: a full film push when the plan asks for
    /// one (teardown + run-indexer). <c>true</c> when no push is planned or the push completed.
    /// </summary>
    internal async Task<bool> PushFilmsIfPlanned(SearchIndexRebuildPlan plan, string? indexName)
    {
        if (!plan.PushFilms)
        {
            return true;
        }

        var pushed = await rebuildFilmPush.PushAfterRebuild(indexName!, CancellationToken.None);
        if (!pushed)
        {
            logger.LogError(
                "The rebuilt index '{IndexName}' has not had every film pushed back. Run 'FilmSearchPusher --full' (or wait for the scheduled refresh) to restore them.",
                indexName);
        }

        return pushed;
    }

    private async Task RunIndexerWithRetries(CreateSearchIndexRequest request, string? indexerName)
    {
        var executedAttempts = 0;
        long totalDocsSucceeded = 0;
        long? previousIndexedDocumentCount = null;
        DateTimeOffset? previousExecutionStart = null;

        void LogFinalSummary(string terminalReason)
        {
            logger.LogInformation(
                "Indexer aggregate summary: Attempts={Attempts}; TotalDocsSucceeded={TotalDocsSucceeded}; TerminalReason={TerminalReason}",
                executedAttempts,
                totalDocsSucceeded,
                terminalReason);
        }

        if (string.IsNullOrWhiteSpace(indexerName))
        {
            logger.LogWarning(
                "Run-indexer requested without --indexer name. Running single trigger without monitoring.");
            var x = await searchIndexerService.RunIndexer();
            logger.LogInformation("Indexer trigger result: {IndexerState}.", x.IndexerState);
            LogFinalSummary($"NoIndexerName:{x.IndexerState}");
            return;
        }

        var maxAttempts = Math.Max(1, request.RunIndexerMaxAttempts);
        var pollInterval = TimeSpan.FromSeconds(Math.Max(2, request.RunIndexerPollSeconds));
        var maxWaitDuration = TimeSpan.FromSeconds(Math.Max(1, request.RunIndexerMaxWaitSeconds));

        logger.LogInformation(
            "Indexer monitor configuration: MaxAttempts={MaxAttempts}; PollInterval={PollInterval}; MaxWaitPerAttempt={MaxWaitPerAttempt}",
            maxAttempts,
            pollInterval,
            maxWaitDuration);

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            logger.LogInformation(
                "Indexer attempt {Attempt}/{MaxAttempts}: triggering indexer '{IndexerName}'.",
                attempt,
                maxAttempts,
                indexerName);

            var attemptTriggeredAtUtc = DateTimeOffset.UtcNow;
            var runState = new IndexerStateWrapper(await TriggerNamedIndexer(indexerName));
            logger.LogInformation(
                "Indexer attempt {Attempt}/{MaxAttempts}: trigger state = {IndexerState}.",
                attempt,
                maxAttempts,
                runState.IndexerState);

            // A quota batch ends and the next RunIndexer call returns immediately.
            // Correlate only on a start time after that batch, otherwise the
            // previous execution is read again and the document count looks stuck.
            var requiresNewRunCorrelation = runState.IndexerState == IndexerState.Executed
                                            || previousExecutionStart.HasValue;
            var minRunStartUtc = previousExecutionStart?.AddTicks(1)
                                 ?? (requiresNewRunCorrelation
                                     ? attemptTriggeredAtUtc.AddSeconds(-1)
                                     : null);

            var status = await WaitForIndexerCompletion(indexerName, pollInterval, minRunStartUtc, maxWaitDuration);
            var result = GetCorrelatedExecutionResult(status, minRunStartUtc);
            if (result == null)
            {
                executedAttempts++;
                logger.LogError(
                    "Indexer attempt {Attempt}/{MaxAttempts}: no correlated execution result was found; stopping automation.",
                    attempt,
                    maxAttempts);
                LogFinalSummary("NoCorrelatedExecutionResult");
                throw new InvalidOperationException(
                    $"Indexer attempt {attempt}/{maxAttempts} completed without a correlated execution result for indexer '{indexerName}'.");
            }

            if (result.Status == IndexerExecutionStatus.InProgress ||
                result.Status == IndexerExecutionStatus.Reset)
            {
                executedAttempts++;
                logger.LogWarning(
                    "Indexer attempt {Attempt}/{MaxAttempts}: max wait exceeded with indexer still reporting {Status}; treating as retryable stall.",
                    attempt,
                    maxAttempts,
                    result.Status);
                if (attempt < maxAttempts)
                {
                    continue;
                }

                LogFinalSummary($"MaxAttemptsReachedWithStallStatus:{result.Status}");
                throw new InvalidOperationException(
                    $"Indexer '{indexerName}' reached max attempts ({maxAttempts}) stalled with status '{result.Status}'.");
            }

            executedAttempts++;
            totalDocsSucceeded += result.ItemCount;
            if (result.StartTime.HasValue)
            {
                previousExecutionStart = result.StartTime;
            }
            logger.LogInformation(
                "Indexer attempt {Attempt}/{MaxAttempts} completed. Status={Status}; DocsSucceeded={ItemCount}; Errors={FailedCount}; StartTime={StartTime}; EndTime={EndTime}; Message={Message}",
                attempt,
                maxAttempts,
                result.Status,
                result.ItemCount,
                result.FailedItemCount,
                result.StartTime,
                result.EndTime,
                result.ErrorMessage ?? string.Empty);

            try
            {
                var currentIndexedDocumentCount = await GetIndexedDocumentCount();
                if (previousIndexedDocumentCount.HasValue)
                {
                    var deltaSincePrevious = currentIndexedDocumentCount - previousIndexedDocumentCount.Value;
                    logger.LogInformation(
                        "Indexer attempt {Attempt}/{MaxAttempts} index count: CurrentTotal={CurrentTotal}; DeltaSincePrevious={DeltaSincePrevious}",
                        attempt,
                        maxAttempts,
                        currentIndexedDocumentCount,
                        deltaSincePrevious);

                    if (deltaSincePrevious <= 0)
                    {
                        throw new InvalidOperationException(
                            $"Indexer attempt {attempt}/{maxAttempts} did not increase index document count. Previous={previousIndexedDocumentCount.Value}; Current={currentIndexedDocumentCount}.");
                    }
                }
                else
                {
                    logger.LogInformation(
                        "Indexer attempt {Attempt}/{MaxAttempts} index count: CurrentTotal={CurrentTotal}; Baseline=true",
                        attempt,
                        maxAttempts,
                        currentIndexedDocumentCount);
                }

                previousIndexedDocumentCount = currentIndexedDocumentCount;
            }
            catch (InvalidOperationException)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex,
                    "Indexer attempt {Attempt}/{MaxAttempts}: unable to query index document count.",
                    attempt,
                    maxAttempts);
            }

            if (result.Status == IndexerExecutionStatus.Success)
            {
                logger.LogInformation(
                    "Indexer completed successfully on attempt {Attempt}/{MaxAttempts}.",
                    attempt,
                    maxAttempts);
                LogFinalSummary("Success");
                return;
            }

            if (!IsRetryableFailure(result))
            {
                logger.LogError(
                    "Indexer failed with non-retryable status on attempt {Attempt}/{MaxAttempts}. Stopping reruns.",
                    attempt,
                    maxAttempts);
                LogFinalSummary($"NonRetryableFailure:{result.Status}");
                throw new InvalidOperationException(
                    $"Indexer attempt {attempt}/{maxAttempts} failed with status '{result.Status}'. {result.ErrorMessage}");
            }
        }

        logger.LogWarning(
            "Indexer reached max attempts ({MaxAttempts}) and still has retryable completion status.",
            maxAttempts);
        LogFinalSummary("MaxAttemptsReachedWithRetryableFailure");
        throw new InvalidOperationException(
            $"Indexer '{indexerName}' reached max attempts ({maxAttempts}) with retryable failures.");
    }

    private async Task<SearchIndexerStatus> WaitForIndexerCompletion(
        string indexerName,
        TimeSpan pollInterval,
        DateTimeOffset? minRunStartUtc = null,
        TimeSpan? maxWaitDuration = null)
    {
        var deadline = maxWaitDuration.HasValue
            ? DateTimeOffset.UtcNow.Add(maxWaitDuration.Value)
            : (DateTimeOffset?)null;

        while (true)
        {
            var statusResponse = await searchIndexerClient.GetIndexerStatusAsync(indexerName);
            var status = statusResponse.Value;
            var result = GetCorrelatedExecutionResult(status, minRunStartUtc);
            if (result == null)
            {
                if (deadline.HasValue && DateTimeOffset.UtcNow >= deadline.Value)
                {
                    logger.LogWarning(
                        "WaitForIndexerCompletion: max wait of {MaxWaitDuration} exceeded without finding a correlated execution result; returning current status.",
                        maxWaitDuration);
                    return status;
                }

                await Task.Delay(pollInterval);
                continue;
            }

            if (result.Status == IndexerExecutionStatus.InProgress ||
                result.Status == IndexerExecutionStatus.Reset)
            {
                if (deadline.HasValue && DateTimeOffset.UtcNow >= deadline.Value)
                {
                    logger.LogWarning(
                        "WaitForIndexerCompletion: max wait of {MaxWaitDuration} exceeded with indexer still reporting {Status}; returning stale status to caller.",
                        maxWaitDuration,
                        result.Status);
                    return status;
                }

                await Task.Delay(pollInterval);
                continue;
            }

            return status;
        }
    }

    private static IndexerExecutionResult? GetCorrelatedExecutionResult(
        SearchIndexerStatus status,
        DateTimeOffset? minRunStartUtc)
    {
        var candidates = new List<IndexerExecutionResult>();
        if (status.LastResult != null)
        {
            candidates.Add(status.LastResult);
        }

        foreach (var execution in status.ExecutionHistory)
        {
            if (execution != null)
            {
                candidates.Add(execution);
            }
        }

        var index = IndexerExecutionCorrelation.LatestIndex(
            minRunStartUtc,
            candidates.Select(candidate => new IndexerExecutionCandidate(candidate.StartTime, candidate.EndTime)).ToList());
        return index is null ? null : candidates[index.Value];
    }

    private async Task<IndexerState> TriggerNamedIndexer(string indexerName)
    {
        try
        {
            var response = await searchIndexerClient.RunIndexerAsync(indexerName);
            if (response.Status != (int)HttpStatusCode.Accepted)
            {
                logger.LogError(
                    "Failure to run indexer '{IndexerName}' with status '{ResponseStatus}' and reason '{ResponseReasonPhrase}'.",
                    indexerName,
                    response.Status,
                    response.ReasonPhrase);
                return IndexerState.Failure;
            }

            logger.LogInformation("Ran indexer '{IndexerName}'.", indexerName);
            return IndexerState.Executed;
        }
        catch (RequestFailedException ex) when (ex.Status == (int)HttpStatusCode.TooManyRequests)
        {
            logger.LogError(ex, "Too Many Requests. Failure to run indexer '{IndexerName}'.", indexerName);
            return IndexerState.TooManyRequests;
        }
        catch (RequestFailedException ex) when (ex.Status == (int)HttpStatusCode.Conflict)
        {
            logger.LogError(ex, "Indexer already running. Failure to run indexer '{IndexerName}'.", indexerName);
            return IndexerState.AlreadyRunning;
        }
        catch (RequestFailedException ex)
        {
            logger.LogError(ex,
                "Failure to run indexer '{IndexerName}' with status '{ExStatus}' and message '{ExMessage}'.",
                indexerName,
                ex.Status,
                ex.Message);
            return IndexerState.Failure;
        }
    }

    private async Task UpdateExistingIndexAndDataSource(CreateSearchIndexRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.IndexName))
        {
            throw new InvalidOperationException("--update-existing requires --index.");
        }

        if (string.IsNullOrWhiteSpace(request.DataSourceName))
        {
            throw new InvalidOperationException("--update-existing requires --datasource.");
        }

        await EnsureMissingEpisodeSearchFields(request.IndexName);
        await CreateDataSource(request);
        logger.LogInformation(
            "Updated data source '{DataSourceName}' Cosmos SQL. Index '{IndexName}' kept in place.",
            request.DataSourceName,
            request.IndexName);

        if (request.ResetIndexer)
        {
            if (string.IsNullOrWhiteSpace(request.IndexerName))
            {
                throw new InvalidOperationException("--reset-indexer requires --indexer.");
            }

            await searchIndexerClient.ResetIndexerAsync(request.IndexerName);
            logger.LogInformation("Reset indexer '{IndexerName}' high-water mark.", request.IndexerName);
        }
    }

    private async Task EnsureMissingEpisodeSearchFields(string indexName)
    {
        var index = await searchIndexClient.GetIndexAsync(indexName);
        var fields = index.Value.Fields;
        var desired = EpisodeSearchFieldBuilder().Build(typeof(EpisodeSearchRecord));
        var added = new List<string>();
        foreach (var field in desired)
        {
            if (fields.Any(existing => string.Equals(existing.Name, field.Name, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            fields.Add(field);
            added.Add(field.Name);
        }

        if (added.Count == 0)
        {
            logger.LogInformation("Index '{IndexName}' already has every EpisodeSearchRecord field.", indexName);
            return;
        }

        await searchIndexClient.CreateOrUpdateIndexAsync(index.Value);
        logger.LogInformation(
            "Added EpisodeSearchRecord fields to index '{IndexName}': {FieldNames}.",
            indexName,
            string.Join(", ", added));
    }

    private static FieldBuilder EpisodeSearchFieldBuilder() => new()
    {
        Serializer = new JsonObjectSerializer(new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        })
    };

    /// <summary>
    /// Fails before any change when the service cannot hold the result: the episode, TV and news pairs need three
    /// data sources and three indexers (the Free-tier limit), and anything else already on the service (counted in
    /// its usage, and not one of the pairs this run deletes or re-creates) still takes a slot. A leftover Film pair is
    /// deleted before the siblings are created, so it does not count. Without this, a teardown would delete the
    /// index and then stop on the last sibling create.
    /// </summary>
    private async Task EnsureSiblingQuotaFits(CreateSearchIndexRequest request, SearchIndexRebuildPlan plan)
    {
        if (!plan.EnsureSiblings)
        {
            return;
        }

        var counters = (await searchIndexClient.GetServiceStatisticsAsync())?.Value?.Counters;
        var siblings = PlayableSearchSources.Siblings(_cosmosDbSettings, request.IndexName!);
        var needed = 1 + siblings.Count;
        var dataSourceQuota = counters?.DataSourceCounter?.Quota;
        var indexerQuota = counters?.IndexerCounter?.Quota;
        if (dataSourceQuota < needed || indexerQuota < needed)
        {
            throw new InvalidOperationException(
                $"The search service allows {dataSourceQuota} data sources and {indexerQuota} indexers, but the episode, TV and news indexers need {needed} of each. Nothing was changed.");
        }

        var (filmDataSource, filmIndexer) = PlayableSearchSources.RetiredFilm(request.IndexName!);
        var projectedDataSources = await ProjectedCount(
            counters?.DataSourceCounter?.Usage,
            siblings.Select(x => x.DataSourceName).Append(filmDataSource),
            request.DataSourceName,
            TryGetDataSource,
            siblings.Count);
        var projectedIndexers = await ProjectedCount(
            counters?.IndexerCounter?.Usage,
            siblings.Select(x => x.IndexerName).Append(filmIndexer),
            request.IndexerName,
            TryGetIndexer,
            siblings.Count);
        if (projectedDataSources > dataSourceQuota || projectedIndexers > indexerQuota)
        {
            throw new InvalidOperationException(
                $"After this run the search service would hold {projectedDataSources} data sources and {projectedIndexers} indexers, but it allows {dataSourceQuota} and {indexerQuota}. " +
                "Something other than the episode, TV, news and retired Film pairs is using a slot. Nothing was changed.");
        }
    }

    /// <summary>
    /// Usage after the run: current usage, minus the managed items that exist now (each is deleted or re-created),
    /// plus the items the run leaves behind (the siblings, and the episode item when it is named).
    /// </summary>
    private static async Task<long?> ProjectedCount<T>(
        long? usage,
        IEnumerable<string> managedNames,
        string? episodeName,
        Func<string, Task<T?>> tryGet,
        int siblingCount) where T : class
    {
        if (usage is null)
        {
            return null;
        }

        var names = managedNames.ToList();
        if (!string.IsNullOrWhiteSpace(episodeName))
        {
            names.Add(episodeName);
        }

        var existing = 0;
        foreach (var name in names.Distinct(StringComparer.Ordinal))
        {
            if (await tryGet(name) != null)
            {
                existing++;
            }
        }

        return usage.Value - existing + siblingCount + (string.IsNullOrWhiteSpace(episodeName) ? 0 : 1);
    }

    /// <summary>
    /// Deletes the Film data source and indexer an earlier version scheduled. Films are pushed by FilmSearchPusher, and
    /// on a Free-tier service the Film pair would take the slot the TV or news sibling needs.
    /// </summary>
    private async Task RetireFilmPullIndexer(string indexName)
    {
        var (dataSourceName, indexerName) = PlayableSearchSources.RetiredFilm(indexName);
        var hadIndexer = await TryGetIndexer(indexerName) != null;
        var hadDataSource = await TryGetDataSource(dataSourceName) != null;
        if (!hadIndexer && !hadDataSource)
        {
            return;
        }

        await DeleteIndexerIfPresent(indexerName);
        await DeleteDataSourceIfPresent(dataSourceName);
        logger.LogWarning(
            "Deleted the retired Film pull indexer '{IndexerName}' / data source '{DataSourceName}'. Film documents already in the index stay; FilmSearchPusher keeps them current.",
            indexerName, dataSourceName);
    }

    private async Task EnsureSiblingPlayableIndexers(CreateSearchIndexRequest request)
    {
        await RetireFilmPullIndexer(request.IndexName!);
        foreach (var source in PlayableSearchSources.Siblings(_cosmosDbSettings, request.IndexName!))
        {
            await EnsureSiblingPlayableIndexer(request, source);
        }
    }

    private async Task EnsureSiblingPlayableIndexer(CreateSearchIndexRequest request, PlayableSearchSources.Source source)
    {
        var connectionString =
            $"AccountEndpoint={_cosmosDbSettings.Endpoint};Database={_cosmosDbSettings.DatabaseId};AccountKey={_cosmosDbSettings.AuthKeyOrResourceToken}";
        var hadDataSource = await TryGetDataSource(source.DataSourceName) != null;
        var container = new SearchIndexerDataContainer(source.ContainerName) { Query = source.Query };
        var dataSource = new SearchIndexerDataSourceConnection(
            source.DataSourceName,
            SearchIndexerDataSourceType.CosmosDb,
            connectionString,
            container)
        {
            DataChangeDetectionPolicy = new HighWaterMarkChangeDetectionPolicy("_ts")
        };
        await searchIndexerClient.CreateOrUpdateDataSourceConnectionAsync(dataSource);
        logger.LogInformation(
            "{Action} playable data source '{DataSourceName}' for {ContentKind}.",
            hadDataSource ? "Updated" : "Created",
            source.DataSourceName,
            source.ContentKind);

        var hadIndexer = await TryGetIndexer(source.IndexerName) != null;
        var nextIndex = DateTimeOffset.Now.Add(Frequency).Floor(Frequency).Add(IndexAtMinutes);
        var indexer = new SearchIndexer(source.IndexerName, source.DataSourceName, request.IndexName)
        {
            Schedule = new IndexingSchedule(Frequency) { StartTime = nextIndex },
            Description = source.ContentKind,
            Parameters = new IndexingParameters
            {
                MaxFailedItems = 0,
                MaxFailedItemsPerBatch = 0,
                Configuration = { { "assumeOrderByHighWaterMarkColumn", true } }
            }
        };
        await searchIndexerClient.CreateOrUpdateIndexerAsync(indexer);
        logger.LogInformation(
            "{Action} playable indexer '{IndexerName}' for {ContentKind}.",
            hadIndexer ? "Updated" : "Created",
            source.IndexerName,
            source.ContentKind);
    }

    private async Task<Azure.Response<SearchIndexer>> CreateIndexer(CreateSearchIndexRequest request)
    {
        var nextIndex = DateTimeOffset.Now
            .Add(Frequency)
            .Floor(Frequency)
            .Add(IndexAtMinutes);

        var indexingSchedule = new IndexingSchedule(Frequency) { StartTime = nextIndex };
        var searchIndexer = new SearchIndexer(request.IndexerName, request.DataSourceName, request.IndexName)
        {
            Schedule = indexingSchedule,
            Description = string.Empty,
            Parameters = new IndexingParameters
            {
                MaxFailedItems = 0,
                MaxFailedItemsPerBatch = 0,
                Configuration =
                {
                    { "assumeOrderByHighWaterMarkColumn", true }
                }
            }
        };
        return await searchIndexerClient.CreateOrUpdateIndexerAsync(searchIndexer);
    }

    private async Task<Azure.Response<SearchIndexerDataSourceConnection>> CreateDataSource(
        CreateSearchIndexRequest request)
    {
        var connectionString =
            $"AccountEndpoint={_cosmosDbSettings.Endpoint};Database={_cosmosDbSettings.DatabaseId};AccountKey={_cosmosDbSettings.AuthKeyOrResourceToken}";

        var query = EpisodeDataSourceQuery();
        var searchIndexDataContainer = new SearchIndexerDataContainer(_cosmosDbSettings.EpisodesContainer)
        {
            Query = query
        };
        var searchIndexDataSourceConnection = new SearchIndexerDataSourceConnection(request.DataSourceName,
            SearchIndexerDataSourceType.CosmosDb, connectionString, searchIndexDataContainer)
        {
            DataChangeDetectionPolicy = new HighWaterMarkChangeDetectionPolicy("_ts")
        };

        return await searchIndexerClient.CreateOrUpdateDataSourceConnectionAsync(searchIndexDataSourceConnection);
    }

    /// <summary>
    /// Cosmos SQL for the episode data source (<c>--datasource</c>). Its WHERE clause is
    /// <see cref="ActiveEpisodesFilter"/>, so episodes of removed podcasts are never indexed.
    /// </summary>
    internal static string EpisodeDataSourceQuery()
    {
        // IMAGE PROJECTION — this SQL is the pull-path mirror of the push-path C# helper
        // SearchEpisodeImage (RedditPodcastPoster.EntitySearchIndexer), the single documented source
        // of truth. Cosmos SQL cannot call C#, so the two are kept in sync. The rules:
        //   1. image = youtube ?? spotify ?? apple ?? other  (first available, YouTube-first).
        //   2. LOSS-LESS COMPACTION: the winner is stored as a short token the client expands back
        //      to the EXACT same URL (never a coarse quality guess):
        //        - YouTube "y{q}": a standard i.ytimg.com/vi/{youTubeId}/{quality}.jpg thumbnail for
        //          this episode's video (the placeholder-safe image chosen at ingestion). The video
        //          id is dropped (== youtubeId) and the quality is one char mapped from the filename
        //          AS-IS: x=maxresdefault, s=sddefault, h=hqdefault, m=mqdefault, d=default.
        //        - Spotify "s{id}": a standard i.scdn.co/image/{id} cover (single segment, no
        //          query/fragment) -> drop the fixed prefix.
        //        - Apple "a{n}{path}": a standard is{n}-ssl.mzstatic.com/image/thumb/{path} artwork
        //          -> drop the fixed prefix, keep host digit {n} and the deep {path} verbatim.
        //      Any other shape (other art, non-standard URL, thumbnail for a different video, a URL
        //      with a query) is kept as its FULL URL in image — nothing lossy is dropped.
        //   3. image is always non-null. When there is no image it is an EMPTY STRING, never null:
        //      Azure AI Search merge ignores null source values, so an empty string (or a real
        //      value) is required to clear/overwrite a previously-indexed image during incremental
        //      (high-water-mark) reindexing (e.g. a stale Spotify cover before YouTube).
        //   3b. #1500: an episode whose image a curator removed (e.imageRemoved = true) projects "-"
        //      (Episode.ImageRemovedSearchToken), never "", so clients show no art instead of the
        //      YouTube thumbnail they synthesize from youtubeId for an empty image.
        //   4. youtubeImageVariant has been removed entirely (field no longer exists on the index):
        //      a full reindex / index recreate is required after deploy so every document carries a
        //      lossless `image` token/URL and clients no longer rely on the coarse variant.
        // IMAGE PROJECTION — pull-path mirror of SearchEpisodeImage / EpisodeServicePresence
        // CoalescedImage. Catalog services.*.image only (Phase 2 backfill is source of truth).
        const string spotifyPrefix = "https://i.scdn.co/image/";
        const string appleHostTail = "-ssl.mzstatic.com/image/thumb/";
        var applePrefixLength = "https://is".Length + 1 + appleHostTail.Length;
        // Podcast episodes container only: nested ids.youtube. Catalogue Film/TV/News use sibling
        // datasources + PlayableSearchSql (c.youTubeId) — do not fall back to leftover e.youTubeId.
        const string youTubeIdExpr =
            @"IIF(IS_DEFINED(e.ids.youtube) AND e.ids.youtube != """", e.ids.youtube, """")";
        const string youtubeImageExpr = @"e.services.youtube.image";
        const string spotifyImageExpr = @"e.services.spotify.image";
        const string appleImageExpr = @"e.services.apple.image";
        const string appleUrlExpr = @"e.services.apple.url";
        // Catalog-driven: must match StreamingServiceCatalog.ImageCoalesceOrder / SearchEncodedKeys
        // (and therefore SearchEpisodeImage / SearchEpisodeServices push-path).
        var coalescedImageFallback = SearchIndexCosmosSql.CoalescedImageFallback(StreamingServiceCatalog.ImageCoalesceOrder);
        var svcProjection = SearchIndexCosmosSql.SvcProjection(StreamingServiceCatalog.SearchEncodedKeys);
        var isYouTubeToken =
            @$"(IS_DEFINED({youtubeImageExpr}) AND {youTubeIdExpr} != """"
                AND STARTSWITH({youtubeImageExpr}, CONCAT(""https://i.ytimg.com/vi/"", {youTubeIdExpr}, ""/""))
                AND (ENDSWITH({youtubeImageExpr}, ""/maxresdefault.jpg"")
                    OR ENDSWITH({youtubeImageExpr}, ""/sddefault.jpg"")
                    OR ENDSWITH({youtubeImageExpr}, ""/hqdefault.jpg"")
                    OR ENDSWITH({youtubeImageExpr}, ""/mqdefault.jpg"")
                    OR ENDSWITH({youtubeImageExpr}, ""/default.jpg"")))";
        var youTubeToken =
            @$"CONCAT(""y"",
                IIF(ENDSWITH({youtubeImageExpr}, ""/maxresdefault.jpg""), ""x"",
                    IIF(ENDSWITH({youtubeImageExpr}, ""/sddefault.jpg""), ""s"",
                        IIF(ENDSWITH({youtubeImageExpr}, ""/hqdefault.jpg""), ""h"",
                            IIF(ENDSWITH({youtubeImageExpr}, ""/mqdefault.jpg""), ""m"", ""d"")))))";
        var isSpotifyToken =
            @$"((NOT {isYouTubeToken}) AND IS_DEFINED({spotifyImageExpr})
                AND STARTSWITH({spotifyImageExpr}, ""{spotifyPrefix}"")
                AND LENGTH({spotifyImageExpr}) > {spotifyPrefix.Length}
                AND (NOT CONTAINS(SUBSTRING({spotifyImageExpr}, {spotifyPrefix.Length}, LENGTH({spotifyImageExpr}) - {spotifyPrefix.Length}), ""/""))
                AND (NOT CONTAINS({spotifyImageExpr}, ""?""))
                AND (NOT CONTAINS({spotifyImageExpr}, ""#"")))";
        var spotifyToken =
            @$"CONCAT(""s"", SUBSTRING({spotifyImageExpr}, {spotifyPrefix.Length}, LENGTH({spotifyImageExpr}) - {spotifyPrefix.Length}))";
        var isAppleToken =
            @$"((NOT {isYouTubeToken}) AND (NOT {isSpotifyToken}) AND IS_DEFINED({appleImageExpr})
                AND (STARTSWITH({appleImageExpr}, ""https://is1{appleHostTail}"")
                    OR STARTSWITH({appleImageExpr}, ""https://is2{appleHostTail}"")
                    OR STARTSWITH({appleImageExpr}, ""https://is3{appleHostTail}"")
                    OR STARTSWITH({appleImageExpr}, ""https://is4{appleHostTail}"")
                    OR STARTSWITH({appleImageExpr}, ""https://is5{appleHostTail}"")))";
        var appleToken =
            @$"CONCAT(""a"", SUBSTRING({appleImageExpr}, 10, 1), SUBSTRING({appleImageExpr}, {applePrefixLength}, LENGTH({appleImageExpr}) - {applePrefixLength}))";
        var query = @$"SELECT
                            e.id,
                            {PlayableSearchSql.EpisodeUnifiedColumns()},
                            e.release,
                            IIF(ENDSWITH(e.duration, "".0000000""), SUBSTRING(e.duration, 0, LENGTH(e.duration) - 8), e.duration) as duration,
                            IIF(IS_DEFINED(e.ids.spotify) AND e.ids.spotify != """", e.ids.spotify, null) as spotifyId,
                            IIF(IS_DEFINED(e.ids.apple), ToString(e.ids.apple), null) as appleId,
                            {PlayableSearchSql.ApplePodcastIdFromUrlExpression(appleUrlExpr)} as podcastAppleId,
                            IIF({youTubeIdExpr} != """", {youTubeIdExpr}, null) as youtubeId,
                            (e.services.bbcIplayer.url ?? e.services.bbcSounds.url) as bbc,
                            e.services.internetArchive.url as internetArchive,
                            {svcProjection} as svc,
                            e.subjects as subjects,
                            e.publisherSearchTerms as publisherSearchTerms,
                            e.searchTerms as episodeSearchTerms,
                            IIF(IS_DEFINED(e.imageRemoved) AND e.imageRemoved = true, ""{RedditPodcastPoster.Models.Episodes.Episode.ImageRemovedSearchToken}"",
                                IIF({isYouTubeToken}, {youTubeToken},
                                    IIF({isSpotifyToken}, {spotifyToken},
                                        IIF({isAppleToken}, {appleToken},
                                            ({coalescedImageFallback}) ?? """")))) as image,
                            e.lang as lang,
                            {PlayableSearchSql.YouTubeAlternatesProjection("e")} as youTubeAlternates,
                            e._ts
                            FROM episodes e
                            WHERE {ActiveEpisodesFilter}
                              and e._ts >= @HighWaterMark
                            ORDER BY e._ts";
        query = Whitespace.Replace(query, " ").Trim();
        return query;
    }

    private async Task<Azure.Response<SearchIndex>> CreateIndex(CreateSearchIndexRequest request)
    {
        var index = new SearchIndex(request.IndexName)
        {
            Fields = EpisodeSearchFieldBuilder().Build(typeof(EpisodeSearchRecord)),
            DefaultScoringProfile = string.Empty,
            CorsOptions = new CorsOptions(["*"]) { MaxAgeInSeconds = 300 }
        };
        return await searchIndexClient.CreateOrUpdateIndexAsync(index);
    }

    private async Task TearDown(CreateSearchIndexRequest request, SearchIndexRebuildPlan plan)
    {
        if (plan.TearDownSiblings)
        {
            foreach (var source in PlayableSearchSources.Siblings(_cosmosDbSettings, request.IndexName!))
            {
                await DeleteIndexerIfPresent(source.IndexerName);
                await DeleteDataSourceIfPresent(source.DataSourceName);
            }
        }

        Response result;
        if (!string.IsNullOrWhiteSpace(request.IndexerName))
        {
            result = await searchIndexerClient.DeleteIndexerAsync(request.IndexerName, CancellationToken.None);
            if (result.Status != (int)HttpStatusCode.NoContent && result.Status != (int)HttpStatusCode.NotFound)
            {
                throw new InvalidOperationException(
                    $"Unable to tear-down indexer '{request.IndexerName}': HTTP {result.Status} {result.ReasonPhrase}.");
            }

            logger.LogInformation("Tear-down indexer '{IndexerName}': HTTP {Status}.", request.IndexerName, result.Status);
        }

        if (!string.IsNullOrWhiteSpace(request.IndexName))
        {
            result = await searchIndexClient.DeleteIndexAsync(request.IndexName, CancellationToken.None);
            if (result.Status != (int)HttpStatusCode.NoContent && result.Status != (int)HttpStatusCode.NotFound)
            {
                throw new InvalidOperationException(
                    $"Unable to tear-down index '{request.IndexName}': HTTP {result.Status} {result.ReasonPhrase}.");
            }

            logger.LogInformation("Tear-down index '{IndexName}': HTTP {Status}.", request.IndexName, result.Status);
        }

        if (!string.IsNullOrWhiteSpace(request.DataSourceName))
        {
            result = await searchIndexerClient.DeleteDataSourceConnectionAsync(request.DataSourceName, CancellationToken.None);
            if (result.Status != (int)HttpStatusCode.NoContent && result.Status != (int)HttpStatusCode.NotFound)
            {
                throw new InvalidOperationException(
                    $"Unable to tear-down data-source '{request.DataSourceName}': HTTP {result.Status} {result.ReasonPhrase}.");
            }

            logger.LogInformation("Tear-down data-source '{DataSourceName}': HTTP {Status}.", request.DataSourceName, result.Status);
        }
    }

    private async Task DeleteIndexerIfPresent(string indexerName)
    {
        if (await TryGetIndexer(indexerName) is null)
        {
            logger.LogInformation(
                "Tear-down indexer '{IndexerName}': HTTP {Status}.",
                indexerName,
                (int)HttpStatusCode.NotFound);
            return;
        }

        try
        {
            var result = await searchIndexerClient.DeleteIndexerAsync(indexerName, CancellationToken.None);
            if (result.Status != (int)HttpStatusCode.NoContent && result.Status != (int)HttpStatusCode.NotFound)
            {
                throw new InvalidOperationException(
                    $"Unable to tear-down indexer '{indexerName}': HTTP {result.Status} {result.ReasonPhrase}.");
            }

            logger.LogInformation("Tear-down indexer '{IndexerName}': HTTP {Status}.", indexerName, result.Status);
        }
        catch (RequestFailedException ex) when (ex.Status == (int)HttpStatusCode.NotFound)
        {
            logger.LogInformation("Tear-down indexer '{IndexerName}': HTTP {Status}.", indexerName, ex.Status);
        }
    }

    private async Task DeleteDataSourceIfPresent(string dataSourceName)
    {
        if (await TryGetDataSource(dataSourceName) is null)
        {
            logger.LogInformation(
                "Tear-down data-source '{DataSourceName}': HTTP {Status}.",
                dataSourceName,
                (int)HttpStatusCode.NotFound);
            return;
        }

        try
        {
            var result = await searchIndexerClient.DeleteDataSourceConnectionAsync(dataSourceName, CancellationToken.None);
            if (result.Status != (int)HttpStatusCode.NoContent && result.Status != (int)HttpStatusCode.NotFound)
            {
                throw new InvalidOperationException(
                    $"Unable to tear-down data-source '{dataSourceName}': HTTP {result.Status} {result.ReasonPhrase}.");
            }

            logger.LogInformation("Tear-down data-source '{DataSourceName}': HTTP {Status}.", dataSourceName, result.Status);
        }
        catch (RequestFailedException ex) when (ex.Status == (int)HttpStatusCode.NotFound)
        {
            logger.LogInformation("Tear-down data-source '{DataSourceName}': HTTP {Status}.", dataSourceName, ex.Status);
        }
    }

    private async Task<SearchIndex?> TryGetIndex(string indexName)
    {
        try
        {
            var response = await searchIndexClient.GetIndexAsync(indexName);
            return response.Value;
        }
        catch (RequestFailedException ex) when (ex.Status == (int)HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    private async Task<SearchIndexerDataSourceConnection?> TryGetDataSource(string dataSourceName)
    {
        try
        {
            var response = await searchIndexerClient.GetDataSourceConnectionAsync(dataSourceName);
            return response.Value;
        }
        catch (RequestFailedException ex) when (ex.Status == (int)HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    private async Task<SearchIndexer?> TryGetIndexer(string indexerName)
    {
        try
        {
            var response = await searchIndexerClient.GetIndexerAsync(indexerName);
            return response.Value;
        }
        catch (RequestFailedException ex) when (ex.Status == (int)HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    private static bool IsRetryableFailure(IndexerExecutionResult result)
    {
        return IsTimeoutResult(result) || IsQuotaResult(result);
    }

    private static bool IsTimeoutResult(IndexerExecutionResult result)
    {
        if (result.Status != IndexerExecutionStatus.TransientFailure)
        {
            return false;
        }

        var message = result.ErrorMessage ?? string.Empty;
        return message.Contains("time", StringComparison.OrdinalIgnoreCase) &&
               message.Contains("out", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsQuotaResult(IndexerExecutionResult result)
    {
        if (result.Status != IndexerExecutionStatus.TransientFailure)
        {
            return false;
        }

        var message = result.ErrorMessage ?? string.Empty;
        return message.Contains("quota", StringComparison.OrdinalIgnoreCase);
    }

    private async Task<long> GetIndexedDocumentCount()
    {
        var response = await searchClient.GetDocumentCountAsync();
        return response.Value;
    }

    private async Task LogCosmosEpisodeCounts()
    {
        using var cosmosClient = CreateCosmosClient();
        var container = cosmosClient.GetContainer(_cosmosDbSettings.DatabaseId, _cosmosDbSettings.EpisodesContainer);

        var totalEpisodes = await QueryCosmosCount(container, "SELECT VALUE COUNT(1) FROM episodes e");
        var matchingIndexerFilter = await QueryCosmosCount(container,
            $"SELECT VALUE COUNT(1) FROM episodes e WHERE {ActiveEpisodesFilter}");

        logger.LogInformation(
            "Cosmos episode counts: TotalEpisodes={TotalEpisodes}; MatchingIndexerFilter={MatchingIndexerFilter}",
            totalEpisodes,
            matchingIndexerFilter);
    }

    private async Task<bool> LogPotentialDuplicatePair()
    {
        using var cosmosClient = CreateCosmosClient();
        var container = cosmosClient.GetContainer(_cosmosDbSettings.DatabaseId, _cosmosDbSettings.EpisodesContainer);

        var query = $@"SELECT e.id, e.podcastId, e.title, e.release,
                              IIF(IS_DEFINED(e.ids.spotify) AND e.ids.spotify != """", e.ids.spotify, null) as spotifyId,
                              IIF(IS_DEFINED(e.ids.apple), e.ids.apple, null) as appleId,
                              IIF(IS_DEFINED(e.ids.youtube) AND e.ids.youtube != """", e.ids.youtube, null) as youTubeId,
                              e.podcastName
                       FROM episodes e
                       WHERE {ActiveEpisodesFilter}";
        var iterator = container.GetItemQueryIterator<EpisodeDuplicateSample>(new QueryDefinition(query));
        var seen = new Dictionary<string, EpisodeDuplicateSample>(StringComparer.Ordinal);
        var hasDuplicates = false;

        while (iterator.HasMoreResults)
        {
            var response = await iterator.ReadNextAsync();
            foreach (var item in response)
            {
                var fingerprint = CreateDuplicateFingerprint(item);
                if (string.IsNullOrWhiteSpace(fingerprint))
                {
                    continue;
                }

                if (seen.TryGetValue(fingerprint, out var existing) && existing.Id != item.Id)
                {
                    if (string.Equals(existing.PodcastId, item.PodcastId, StringComparison.OrdinalIgnoreCase))
                    {
                        logger.LogWarning(
                            "Potential duplicate episode pair in Cosmos: Fingerprint={Fingerprint}; First={FirstId}/{FirstPodcastId}/{FirstPodcastName}/{FirstTitle}/{FirstRelease}; Second={SecondId}/{SecondPodcastId}/{SecondPodcastName}/{SecondTitle}/{SecondRelease}",
                            fingerprint,
                            existing.Id,
                            existing.PodcastId,
                            existing.PodcastName ?? string.Empty,
                            existing.Title,
                            existing.Release,
                            item.Id,
                            item.PodcastId,
                            item.PodcastName ?? string.Empty,
                            item.Title,
                            item.Release);
                        hasDuplicates = true;
                    }
                }

                seen[fingerprint] = item;
            }
        }

        if (!hasDuplicates)
        {
            logger.LogInformation("No potential duplicate episode pair was found in Cosmos for the current filter.");
        }
        else
        {
            logger.LogWarning("Potential duplicate episode pairs found. Run FindDuplicateEpisodes for detailed field comparison.");
        }

        return hasDuplicates;
    }

    private static string? CreateDuplicateFingerprint(EpisodeDuplicateSample item)
    {
        if (!string.IsNullOrWhiteSpace(item.SpotifyId))
        {
            return $"spotify:{item.SpotifyId}";
        }

        if (item.AppleId.HasValue)
        {
            return $"apple:{item.AppleId.Value}";
        }

        if (!string.IsNullOrWhiteSpace(item.YouTubeId))
        {
            return $"youtube:{item.YouTubeId}";
        }

        if (string.IsNullOrWhiteSpace(item.PodcastId) || string.IsNullOrWhiteSpace(item.Title) ||
            !item.Release.HasValue)
        {
            return null;
        }

        return $"fallback:{item.PodcastId}|{item.Title.Trim().ToUpperInvariant()}|{item.Release.Value:O}";
    }

    private CosmosClient CreateCosmosClient()
    {
        var options = new CosmosClientOptions();
        if (_cosmosDbSettings.UseGateway == true)
        {
            options.ConnectionMode = ConnectionMode.Gateway;
        }

        return new CosmosClient(_cosmosDbSettings.Endpoint, _cosmosDbSettings.AuthKeyOrResourceToken, options);
    }

    private static async Task<long> QueryCosmosCount(Container container, string queryText)
    {
        var iterator = container.GetItemQueryIterator<long>(new QueryDefinition(queryText));
        while (iterator.HasMoreResults)
        {
            var response = await iterator.ReadNextAsync();
            foreach (var count in response)
            {
                return count;
            }
        }

        return 0;
    }

    [GeneratedRegex(@"\s+", RegexOptions.Multiline | RegexOptions.Compiled)]
    private static partial Regex CreateWhitespaceRegex();

    private sealed class EpisodeDuplicateSample
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;

        [JsonPropertyName("podcastId")]
        public string PodcastId { get; set; } = string.Empty;

        [JsonPropertyName("title")]
        public string Title { get; set; } = string.Empty;

        [JsonPropertyName("release")]
        public DateTime? Release { get; set; }

        [JsonPropertyName("spotifyId")]
        public string? SpotifyId { get; set; }

        [JsonPropertyName("appleId")]
        public long? AppleId { get; set; }

        [JsonPropertyName("youTubeId")]
        public string? YouTubeId { get; set; }

        [JsonPropertyName("podcastName")]
        public string? PodcastName { get; set; }
    }
}