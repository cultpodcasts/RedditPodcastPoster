using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Azure.Cosmos;
using Microsoft.Azure.Cosmos.Linq;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions;
using RedditPodcastPoster.Persistence.Abstractions.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

using RedditPodcastPoster.Persistence.Diagnostics;

using RedditPodcastPoster.Persistence.Writes;

namespace RedditPodcastPoster.Persistence.Repositories;

public class EpisodeRepository(
    Container container,
    ILookupRepository lookupRepository,
    IPodcastRepository podcastRepository,
    ILogger<EpisodeRepository> logger,
    IPlayableWritePolicy? audit = null)
    : IEpisodeRepository
{
    public async Task<Episode?> GetEpisode(Guid podcastId, Guid episodeId)
    {
        try
        {
            return await container.ReadItemAsync<Episode>(episodeId.ToString(), ToPartitionKey(podcastId));
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public Task<ETagged<Episode>?> GetEpisodeWithETag(Guid podcastId, Guid episodeId) =>
        CataloguePlayableFieldPatchOperations.ReadWithETag<Episode>(
            container, episodeId.ToString(), ToPartitionKey(podcastId));

    public async Task<bool> TryReplace(Episode episode, string etag)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(etag);
        if (episode.Id == Guid.Empty || episode.PodcastId == Guid.Empty)
        {
            throw new ArgumentException("Episode Id and PodcastId must be set before replace.");
        }

        EpisodeParentLink.Validate(episode);

        try
        {
            EpisodeServicePresence.FillYouTubeIdFromUrl(episode);
            var stored = await StoredDocument.Read(
                container, episode.Id.ToString(), ToPartitionKey(episode.PodcastId));
            PlayableWritePolicy.SourceLog(stored, episode);
            if (StoredDocument.Matches(stored, episode, etag))
            {
                PlayableWriteProbe.RecordSkipped(episode.Id);
                return true;
            }

            if (stored is { } document)
            {
                audit?.Append(document, episode);
            }

            var response = await container.ReplaceItemAsync(
                episode,
                episode.Id.ToString(),
                ToPartitionKey(episode.PodcastId),
                new ItemRequestOptions { IfMatchEtag = etag });
            PlayableWriteProbe.Record(episode.Id, response?.RequestCharge ?? 0);
            return true;
        }
        catch (CosmosException ex) when (ex.StatusCode is HttpStatusCode.PreconditionFailed
                                             or HttpStatusCode.NotFound)
        {
            logger.LogWarning(
                "{method}: episode '{EpisodeId}' changed or was deleted since it was read ({status}).",
                nameof(TryReplace), episode.Id, ex.StatusCode);
            return false;
        }
    }

    public IAsyncEnumerable<Episode> GetAll()
    {
        return GetAllBy(_ => true);
    }

    public async Task<int> Count()
    {
        var iterator = container.GetItemQueryIterator<int>(
            new QueryDefinition("SELECT VALUE COUNT(1) FROM c"));

        while (iterator.HasMoreResults)
        {
            try
            {
                foreach (var count in await iterator.ReadNextAsync())
                {
                    return count;
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "{method}: error counting episodes.", nameof(Count));
                throw;
            }
        }

        return 0;
    }

    public async Task<int> Count(Guid podcastId)
    {
        var iterator = container.GetItemQueryIterator<int>(
            new QueryDefinition("SELECT VALUE COUNT(1) FROM c WHERE c.podcastId = @podcastId")
                .WithParameter("@podcastId", podcastId.ToString()),
            requestOptions: new QueryRequestOptions
            {
                PartitionKey = ToPartitionKey(podcastId)
            });

        while (iterator.HasMoreResults)
        {
            try
            {
                foreach (var count in await iterator.ReadNextAsync())
                {
                    return count;
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "{method}: error counting episodes by podcast-id '{PodcastId}'.", nameof(Count),
                    podcastId);
                throw;
            }
        }

        return 0;
    }

    public async IAsyncEnumerable<Episode> GetByPodcastId(Guid podcastId)
    {
        var query = container
            .GetItemLinqQueryable<Episode>(requestOptions: new QueryRequestOptions
            {
                PartitionKey = ToPartitionKey(podcastId)
            })
            .Where(x => x.PodcastId == podcastId);

        var items = query.ToFeedIterator();
        while (items.HasMoreResults)
        {
            FeedResponse<Episode> response;
            try
            {
                response = await items.ReadNextAsync();
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "{method}: error retrieving episodes by podcast-id.", nameof(GetByPodcastId));
                throw;
            }

            foreach (var item in response)
            {
                yield return item;
            }
        }
    }

    /// <remarks>
    /// The interface has no token parameter; a consumer's token (<c>ToListAsync(ct)</c> / <c>WithCancellation(ct)</c>)
    /// reaches each Cosmos page read through <see cref="EnumeratorCancellationAttribute"/>.
    /// </remarks>
    public IAsyncEnumerable<Episode> GetByPodcastId(Guid podcastId, Expression<Func<Episode, bool>> selector)
    {
        return GetByPodcastIdCore(podcastId, selector);
    }

    public IAsyncEnumerable<TProjection> GetByPodcastId<TProjection>(
        Guid podcastId,
        Expression<Func<Episode, bool>> selector,
        Expression<Func<Episode, TProjection>> projection)
    {
        return GetByPodcastIdProjectedCore(podcastId, selector, projection);
    }

    private async IAsyncEnumerable<TProjection> GetByPodcastIdProjectedCore<TProjection>(
        Guid podcastId,
        Expression<Func<Episode, bool>> selector,
        Expression<Func<Episode, TProjection>> projection,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var query = container
            .GetItemLinqQueryable<Episode>(requestOptions: new QueryRequestOptions
            {
                PartitionKey = ToPartitionKey(podcastId)
            })
            .Where(x => x.PodcastId == podcastId)
            .Where(selector)
            .Select(projection);

        var items = query.ToFeedIterator();
        while (items.HasMoreResults)
        {
            FeedResponse<TProjection> response;
            try
            {
                response = await items.ReadNextAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "{method}: error retrieving projected episodes by podcast-id.",
                    nameof(GetByPodcastId));
                throw;
            }

            foreach (var item in response)
            {
                yield return item;
            }
        }
    }

    private async IAsyncEnumerable<Episode> GetByPodcastIdCore(
        Guid podcastId,
        Expression<Func<Episode, bool>> selector,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var query = container
            .GetItemLinqQueryable<Episode>(requestOptions: new QueryRequestOptions
            {
                PartitionKey = ToPartitionKey(podcastId)
            })
            .Where(x => x.PodcastId == podcastId)
            .Where(selector);

        var items = query.ToFeedIterator();
        while (items.HasMoreResults)
        {
            FeedResponse<Episode> response;
            try
            {
                response = await items.ReadNextAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "{method}: error retrieving episodes by podcast-id with additional filter.",
                    nameof(GetByPodcastId));
                throw;
            }

            foreach (var item in response)
            {
                yield return item;
            }
        }
    }

    public Task<Episode?> GetMostRecentByPodcastId(Guid podcastId)
    {
        // The podcast partition is scanned and the latest ReleaseUtc is picked in process
        // (see EpisodeMostRecent). Fold while streaming so the full partition is not held in memory.
        return EpisodeMostRecent.OfAsync(GetByPodcastId(podcastId));
    }

    public Task Save(Episode episode) => Write(episode, restore: false);

    public Task Restore(Episode episode) => Write(episode, restore: true);

    private async Task Write(Episode episode, bool restore)
    {
        if (episode.PodcastId == Guid.Empty)
        {
            throw new InvalidOperationException("Episode.PodcastId must be set before saving.");
        }

        if (episode.Id == Guid.Empty)
        {
            throw new InvalidOperationException("Episode.Id must be set before saving.");
        }

        EpisodeParentLink.Validate(episode);

        // Save gate: any path that left services.youtube.url without ids.youtube (search reads the id only).
        EpisodeServicePresence.FillYouTubeIdFromUrl(episode);
        var stored = await StoredDocument.Read(container, episode.Id.ToString(), ToPartitionKey(episode.PodcastId));
        // A restore into a place that holds nothing is the one write whose log comes from the caller.
        if (stored is not null || !restore)
        {
            PlayableWritePolicy.SourceLog(stored, episode);
        }

        if (StoredDocument.Matches(stored, episode))
        {
            PlayableWriteProbe.RecordSkipped(episode.Id);
            return;
        }

        var existingEpisode = StoredDocument.As<Episode>(stored);
        var previousCountedState = existingEpisode is not null && IsCountedForHomepage(existingEpisode);
        var nextCountedState = IsCountedForHomepage(episode);
        if (stored is { } document)
        {
            audit?.Append(document, episode);
        }
        else if (episode.MovedFrom is not null)
        {
            audit?.AppendMovedIn(episode);
        }
        else if (restore)
        {
            audit?.AppendRestored(episode);
        }

        var response = await container.UpsertItemAsync(episode, ToPartitionKey(episode.PodcastId));
        PlayableWriteProbe.Record(episode.Id, response?.RequestCharge ?? 0);
        await UpdateHomePageActiveEpisodeCount(previousCountedState, nextCountedState);
        await UpdatePodcastLatestReleasedOnSave(episode, existingEpisode);
    }

    public async Task Save(IEnumerable<Episode> episodes)
    {
        foreach (var episode in episodes)
        {
            await Save(episode);
        }
    }

    public async Task Delete(Guid podcastId, Guid episodeId) =>
        await DeleteRow(podcastId, episodeId, null);

    public async Task<bool> TryDelete(Guid podcastId, Guid episodeId, string etag)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(etag);
        return await DeleteRow(podcastId, episodeId, new ItemRequestOptions {IfMatchEtag = etag});
    }

    /// <summary>False only when <paramref name="options"/> makes the delete conditional and the row has changed.</summary>
    private async Task<bool> DeleteRow(Guid podcastId, Guid episodeId, ItemRequestOptions? options)
    {
        var existingEpisode = await GetEpisode(podcastId, episodeId);
        try
        {
            await container.DeleteItemAsync<Episode>(episodeId.ToString(), ToPartitionKey(podcastId), options);
            if (existingEpisode is not null && IsCountedForHomepage(existingEpisode))
            {
                await lookupRepository.IncrementHomePageActiveEpisodeCount(-1);
            }

            await UpdatePodcastLatestReleasedOnDelete(podcastId, existingEpisode);
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            // idempotent delete
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.PreconditionFailed)
        {
            logger.LogWarning(
                "{method}: episode '{EpisodeId}' changed since it was read, so it was not deleted.",
                nameof(TryDelete), episodeId);
            return false;
        }

        return true;
    }

    public async Task<EpisodeBulkDeleteResult> DeleteMany(Guid podcastId, IReadOnlyCollection<Episode> episodes)
    {
        // Check the whole batch first, so a refused call deletes nothing.
        if (episodes.FirstOrDefault(episode => episode.PodcastId != podcastId) is { } stranger)
        {
            throw new InvalidOperationException(
                $"Episode '{stranger.Id}' belongs to podcast '{stranger.PodcastId}', not '{podcastId}'.");
        }

        var deleted = 0;
        var missing = 0;
        var throttleRetries = 0;
        var requestCharge = 0d;
        var chargeGate = new object();
        var partitionKey = ToPartitionKey(podcastId);
        await Parallel.ForEachAsync(
            episodes,
            new ParallelOptions { MaxDegreeOfParallelism = CatalogueBulkWrite.Parallelism },
            async (episode, _) =>
            {
                try
                {
                    var response = await CatalogueBulkWrite.RetryThrottled(
                        () => container.DeleteItemAsync<Episode>(episode.Id.ToString(), partitionKey),
                        () => Interlocked.Increment(ref throttleRetries));
                    Interlocked.Increment(ref deleted);
                    lock (chargeGate)
                    {
                        requestCharge += response?.RequestCharge ?? 0;
                    }
                }
                catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
                {
                    Interlocked.Increment(ref missing);
                }
            });

        return new EpisodeBulkDeleteResult(deleted, missing, requestCharge, throttleRetries);
    }

    public async Task PatchGuests(Guid podcastId, Guid episodeId, string[] guests)
    {
        if (podcastId == Guid.Empty)
        {
            throw new InvalidOperationException("podcastId must be set before patching guests.");
        }

        if (episodeId == Guid.Empty)
        {
            throw new InvalidOperationException("episodeId must be set before patching guests.");
        }

        ArgumentNullException.ThrowIfNull(guests);

        if (audit?.Enabled != true)
        {
            await container.PatchItemAsync<Episode>(
                episodeId.ToString(),
                ToPartitionKey(podcastId),
                [PatchOperation.Set("/guests", guests)]);
            return;
        }

        // A patch has no before-image, so the record needs a read, and the ETag keeps it true of what it replaces.
        for (var attempt = 1; ; attempt++)
        {
            var stored = await StoredDocument.Read(container, episodeId.ToString(), ToPartitionKey(podcastId));
            List<PatchOperation> operations = [PatchOperation.Set("/guests", guests)];
            string? etag = null;
            if (stored is { } document)
            {
                var changes = new Dictionary<string, JsonNode?> { ["guests"] = JsonSerializer.SerializeToNode(guests) };
                if (!audit.TryAppend(document, changes, nameof(Episode), episodeId, out var log))
                {
                    return;
                }

                if (log is not null)
                {
                    operations.Add(PatchOperation.Set("/auditLog", log));
                }

                etag = document.TryGetProperty("_etag", out var value) ? value.GetString() : null;
            }

            try
            {
                await container.PatchItemAsync<Episode>(
                    episodeId.ToString(),
                    ToPartitionKey(podcastId),
                    operations,
                    new PatchItemRequestOptions { IfMatchEtag = etag });
                return;
            }
            catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.PreconditionFailed && attempt < 3)
            {
                logger.LogInformation(
                    "{method}: episode '{EpisodeId}' changed while being patched; reading again.",
                    nameof(PatchGuests), episodeId);
            }
        }
    }

    public async Task<Episode?> GetBy(Expression<Func<Episode, bool>> selector)
    {
        var query = container
            .GetItemLinqQueryable<Episode>(requestOptions: new QueryRequestOptions())
            .Where(selector);

        var items = query.ToFeedIterator();
        while (items.HasMoreResults)
        {
            foreach (var item in await items.ReadNextAsync())
            {
                return item;
            }
        }

        return null;
    }

    public async IAsyncEnumerable<Episode> GetAllBy(Expression<Func<Episode, bool>> selector)
    {
        var query = container
            .GetItemLinqQueryable<Episode>(requestOptions: new QueryRequestOptions())
            .Where(selector);

        var items = query.ToFeedIterator();
        while (items.HasMoreResults)
        {
            FeedResponse<Episode> response;
            try
            {
                response = await items.ReadNextAsync();
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "{method}: error retrieving episodes.", nameof(GetAllBy));
                throw;
            }

            foreach (var item in response)
            {
                yield return item;
            }
        }
    }

    public async IAsyncEnumerable<TProjection> GetAllBy<TProjection>(
        Expression<Func<Episode, bool>> selector,
        Expression<Func<Episode, TProjection>> projection)
    {
        var query = container
            .GetItemLinqQueryable<Episode>(requestOptions: new QueryRequestOptions())
            .Where(selector)
            .Select(projection);

        var items = query.ToFeedIterator();
        while (items.HasMoreResults)
        {
            FeedResponse<TProjection> response;
            try
            {
                response = await items.ReadNextAsync();
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "{method}: error retrieving projected episodes.", nameof(GetAllBy));
                throw;
            }

            foreach (var item in response)
            {
                yield return item;
            }
        }
    }

    private static PartitionKey ToPartitionKey(Guid podcastId)
    {
        return new PartitionKey(podcastId.ToString());
    }

    private static bool IsCountedForHomepage(Episode episode)
    {
        return !episode.IsRemoved() && episode.ParentRemoved != true;
    }

    private async Task UpdateHomePageActiveEpisodeCount(bool previousCountedState, bool nextCountedState)
    {
        if (previousCountedState == nextCountedState)
        {
            return;
        }

        await lookupRepository.IncrementHomePageActiveEpisodeCount(nextCountedState ? 1 : -1);
    }

    private async Task UpdatePodcastLatestReleasedOnSave(Episode episode, Episode? existingEpisode)
    {
        var podcast = await podcastRepository.GetPodcast(episode.PodcastId);
        if (podcast == null)
        {
            return;
        }

        if (podcast.LatestReleased == null || episode.ReleaseUtc > podcast.LatestReleased.Value)
        {
            podcast.LatestReleased = episode.ReleaseUtc;
            await podcastRepository.Save(podcast);
            return;
        }

        if (existingEpisode != null &&
            podcast.LatestReleased != null &&
            existingEpisode.ReleaseUtc >= podcast.LatestReleased.Value &&
            episode.ReleaseUtc < existingEpisode.ReleaseUtc)
        {
            await RecomputePodcastLatestReleased(podcast, episode.PodcastId);
        }
    }

    private async Task UpdatePodcastLatestReleasedOnDelete(Guid podcastId, Episode? deletedEpisode)
    {
        if (deletedEpisode == null)
        {
            return;
        }

        var podcast = await podcastRepository.GetPodcast(podcastId);
        if (podcast?.LatestReleased == null || deletedEpisode.ReleaseUtc < podcast.LatestReleased.Value)
        {
            return;
        }

        await RecomputePodcastLatestReleased(podcast, podcastId);
    }

    private async Task RecomputePodcastLatestReleased(Podcast podcast, Guid podcastId)
    {
        var mostRecentEpisode = await GetMostRecentByPodcastId(podcastId);
        var recomputedLatestReleased = mostRecentEpisode?.ReleaseUtc;
        if (podcast.LatestReleased == recomputedLatestReleased)
        {
            return;
        }

        podcast.LatestReleased = recomputedLatestReleased;
        await podcastRepository.Save(podcast);
    }
}
