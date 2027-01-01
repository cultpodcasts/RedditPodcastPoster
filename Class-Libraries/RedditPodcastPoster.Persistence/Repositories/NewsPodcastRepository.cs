using System.Linq.Expressions;
using Microsoft.Azure.Cosmos;
using Microsoft.Azure.Cosmos.Linq;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

using RedditPodcastPoster.Persistence.Writes;

namespace RedditPodcastPoster.Persistence.Repositories;

public class NewsPodcastRepository(
    Container newsPodcastsContainer,
    ILogger<NewsPodcastRepository> logger,
    IFileKeyClaimStore fileKeyClaims,
    Container podcastsContainer,
    IParentKindTransferLockStore transferLocks,
    IParentKindTransferJobStore transferJobs)
    : INewsPodcastRepository, IParentKindTransferWriter<NewsPodcast>
{
    public async Task<NewsPodcast?> GetNewsPodcast(Guid newsPodcastId)
    {
        try
        {
            return await newsPodcastsContainer.ReadItemAsync<NewsPodcast>(
                newsPodcastId.ToString(),
                new PartitionKey(newsPodcastId.ToString()));
        }
        catch (CosmosException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task Save(NewsPodcast podcast)
    {
        await OneParentContainerGuard.EnsureAbsent(podcastsContainer, "Podcasts", podcast.Id);
        await Write(podcast);
    }

    public async Task SaveForTransfer(NewsPodcast podcast, ParentKindTransferLockHandle handle)
    {
        await OneParentContainerGuard.EnsureTransferHeld(transferLocks, transferJobs, podcast.Id, handle);
        await Write(podcast);
    }

    private async Task Write(NewsPodcast podcast)
    {
        var partitionKey = new PartitionKey(podcast.Id.ToString());
        var stored = await StoredDocument.Read(newsPodcastsContainer, podcast.Id.ToString(), partitionKey);
        if (!StoredDocument.Matches(stored, podcast))
        {
            await newsPodcastsContainer.UpsertItemAsync(podcast, partitionKey);
        }

        await fileKeyClaims.Acknowledge(podcast.FileKey);
    }

    public Task<bool> PatchNewsOrganisationName(Guid newsPodcastId, string newsOrganisationName) =>
        NewsShowOrganisationNamePatchOperations.Apply(
            newsPodcastsContainer, newsPodcastId, newsOrganisationName);

    public async Task Delete(Guid newsPodcastId)
    {
        try
        {
            await newsPodcastsContainer.DeleteItemAsync<NewsPodcast>(
                newsPodcastId.ToString(),
                new PartitionKey(newsPodcastId.ToString()));
        }
        catch (CosmosException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            // idempotent delete
        }
    }

    public Task<int> Count()
    {
        var iterator = newsPodcastsContainer.GetItemQueryIterator<int>(
            new QueryDefinition("SELECT VALUE COUNT(1) FROM c"));

        return CatalogueFeed.Count(
            iterator,
            ex => logger.LogError(ex, "{method}: error counting news podcasts.", nameof(Count)));
    }

    public IAsyncEnumerable<NewsPodcast> GetAll()
    {
        var query = newsPodcastsContainer
            .GetItemLinqQueryable<NewsPodcast>(requestOptions: new QueryRequestOptions())
            .AsQueryable();

        return CatalogueFeed.Read(
            query.ToFeedIterator(),
            ex => logger.LogError(ex, "{method}: error retrieving news podcasts.", nameof(GetAll)));
    }

    public async Task<NewsPodcast?> GetBy(Expression<Func<NewsPodcast, bool>> selector)
    {
        var query = newsPodcastsContainer
            .GetItemLinqQueryable<NewsPodcast>(requestOptions: new QueryRequestOptions())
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

    public IAsyncEnumerable<NewsPodcast> GetAllBy(Expression<Func<NewsPodcast, bool>> selector)
    {
        var query = newsPodcastsContainer
            .GetItemLinqQueryable<NewsPodcast>(requestOptions: new QueryRequestOptions())
            .Where(selector);

        return CatalogueFeed.Read(
            query.ToFeedIterator(),
            ex => logger.LogError(ex, "{method}: error retrieving news podcasts with selector.", nameof(GetAllBy)));
    }

    public IAsyncEnumerable<TProjection> GetAllBy<TProjection>(
        Expression<Func<NewsPodcast, bool>> selector,
        Expression<Func<NewsPodcast, TProjection>> projection)
    {
        var query = newsPodcastsContainer
            .GetItemLinqQueryable<NewsPodcast>(requestOptions: new QueryRequestOptions())
            .Where(selector)
            .Select(projection);

        return CatalogueFeed.Read(
            query.ToFeedIterator(),
            ex => logger.LogError(ex, "{method}: error retrieving projected news podcasts.", nameof(GetAllBy)));
    }
}
