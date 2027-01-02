using System.Linq.Expressions;
using Microsoft.Azure.Cosmos;
using Microsoft.Azure.Cosmos.Linq;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

using RedditPodcastPoster.Persistence.Writes;

namespace RedditPodcastPoster.Persistence.Repositories;

public class PodcastRepository(
    Container podcastsContainer,
    ILogger<PodcastRepository> logger,
    IFileKeyClaimStore fileKeyClaims,
    Container newsPodcastsContainer,
    IParentKindTransferLockStore transferLocks,
    IParentKindTransferJobStore transferJobs)
    : IPodcastRepository, IParentKindTransferWriter<Podcast>
{
    public async Task<Podcast?> GetPodcast(Guid podcastId)
    {
        try
        {
            Podcast found = await podcastsContainer.ReadItemAsync<Podcast>(podcastId.ToString(), new PartitionKey(podcastId.ToString()));
            return await ParentTransferVisibility.HiddenFromPodcasts(transferJobs, podcastId) ? null : found;
        }
        catch (CosmosException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task Save(Podcast podcast)
    {
        await OneParentContainerGuard.EnsureAbsent(newsPodcastsContainer, "NewsPodcasts", podcast.Id);
        await Write(podcast);
    }

    public async Task SaveForTransfer(Podcast podcast, ParentKindTransferLockHandle handle)
    {
        await OneParentContainerGuard.EnsureTransferHeld(transferLocks, transferJobs, podcast.Id, handle);
        await Write(podcast);
    }

    private async Task Write(Podcast podcast)
    {
        var partitionKey = new PartitionKey(podcast.Id.ToString());
        var stored = await StoredDocument.Read(podcastsContainer, podcast.Id.ToString(), partitionKey);
        if (!StoredDocument.Matches(stored, podcast))
        {
            await podcastsContainer.UpsertItemAsync(podcast, partitionKey);
        }

        await fileKeyClaims.Acknowledge(podcast.FileKey);
    }

    public async Task Delete(Guid podcastId)
    {
        try
        {
            await podcastsContainer.DeleteItemAsync<Podcast>(
                podcastId.ToString(),
                new PartitionKey(podcastId.ToString()));
        }
        catch (CosmosException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            // idempotent delete
        }
    }

    public async Task<int> Count()
    {
        var hidden = 0;
        foreach (var id in await ParentTransferVisibility.HiddenFromPodcasts(transferJobs))
        {
            if (await StoredDocument.Read(podcastsContainer, id.ToString(), new PartitionKey(id.ToString())) != null)
            {
                hidden++;
            }
        }

        var iterator = podcastsContainer.GetItemQueryIterator<int>(
            new QueryDefinition("SELECT VALUE COUNT(1) FROM c"));

        while (iterator.HasMoreResults)
        {
            try
            {
                foreach (var count in await iterator.ReadNextAsync())
                {
                    return count - hidden;
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "{method}: error counting podcasts.", nameof(Count));
                throw;
            }
        }

        return 0;
    }

    public async IAsyncEnumerable<Podcast> GetAll()
    {
        var query = Visible(
            podcastsContainer.GetItemLinqQueryable<Podcast>(requestOptions: new QueryRequestOptions()),
            await ParentTransferVisibility.HiddenFromPodcasts(transferJobs));

        var iterator = query.ToFeedIterator();
        while (iterator.HasMoreResults)
        {
            FeedResponse<Podcast> response;
            try
            {
                response = await iterator.ReadNextAsync();
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "{method}: error retrieving podcasts.", nameof(GetAll));
                throw;
            }

            foreach (var item in response)
            {
                yield return item;
            }
        }
    }

    public async Task<Podcast?> GetBy(Expression<Func<Podcast, bool>> selector)
    {
        var query = Visible(
                podcastsContainer.GetItemLinqQueryable<Podcast>(requestOptions: new QueryRequestOptions()),
                await ParentTransferVisibility.HiddenFromPodcasts(transferJobs))
            .Where(selector);

        var iterator = query.ToFeedIterator();
        while (iterator.HasMoreResults)
        {
            foreach (var item in await iterator.ReadNextAsync())
            {
                return item;
            }
        }

        return null;
    }

    public async IAsyncEnumerable<Podcast> GetAllBy(Expression<Func<Podcast, bool>> selector)
    {
        var query = Visible(
                podcastsContainer.GetItemLinqQueryable<Podcast>(requestOptions: new QueryRequestOptions()),
                await ParentTransferVisibility.HiddenFromPodcasts(transferJobs))
            .Where(selector);

        var iterator = query.ToFeedIterator();
        while (iterator.HasMoreResults)
        {
            FeedResponse<Podcast> response;
            try
            {
                response = await iterator.ReadNextAsync();
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "{method}: error retrieving podcasts with selector.", nameof(GetAllBy));
                throw;
            }

            foreach (var item in response)
            {
                yield return item;
            }
        }
    }

    public async IAsyncEnumerable<TProjection> GetAllBy<TProjection>(
        Expression<Func<Podcast, bool>> selector,
        Expression<Func<Podcast, TProjection>> projection)
    {
        var query = Visible(
                podcastsContainer.GetItemLinqQueryable<Podcast>(requestOptions: new QueryRequestOptions()),
                await ParentTransferVisibility.HiddenFromPodcasts(transferJobs))
            .Where(selector)
            .Select(projection);

        var iterator = query.ToFeedIterator();
        while (iterator.HasMoreResults)
        {
            FeedResponse<TProjection> response;
            try
            {
                response = await iterator.ReadNextAsync();
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "{method}: error retrieving projected podcasts.", nameof(GetAllBy));
                throw;
            }

            foreach (var item in response)
            {
                yield return item;
            }
        }
    }

    internal static IQueryable<Podcast> Visible(IQueryable<Podcast> query, List<Guid> hidden) =>
        hidden.Count == 0 ? query : query.Where(x => !hidden.Contains(x.Id));
}
