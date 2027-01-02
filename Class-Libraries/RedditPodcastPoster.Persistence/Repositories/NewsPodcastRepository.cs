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
            NewsPodcast found = await newsPodcastsContainer.ReadItemAsync<NewsPodcast>(
                newsPodcastId.ToString(),
                new PartitionKey(newsPodcastId.ToString()));
            return await ParentTransferVisibility.HiddenFromNewsPodcasts(transferJobs, newsPodcastId) ? null : found;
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

    public async Task<int> Count()
    {
        var hidden = 0;
        foreach (var id in await ParentTransferVisibility.HiddenFromNewsPodcasts(transferJobs))
        {
            if (await StoredDocument.Read(newsPodcastsContainer, id.ToString(), new PartitionKey(id.ToString())) != null)
            {
                hidden++;
            }
        }

        var iterator = newsPodcastsContainer.GetItemQueryIterator<int>(
            new QueryDefinition("SELECT VALUE COUNT(1) FROM c"));

        return await CatalogueFeed.Count(
            iterator,
            ex => logger.LogError(ex, "{method}: error counting news podcasts.", nameof(Count))) - hidden;
    }

    public async IAsyncEnumerable<NewsPodcast> GetAll()
    {
        var query = await Visible();

        await foreach (var item in CatalogueFeed.Read(
                           query.ToFeedIterator(),
                           ex => logger.LogError(ex, "{method}: error retrieving news podcasts.", nameof(GetAll))))
        {
            yield return item;
        }
    }

    public async Task<NewsPodcast?> GetBy(Expression<Func<NewsPodcast, bool>> selector)
    {
        var query = (await Visible()).Where(selector);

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

    public async IAsyncEnumerable<NewsPodcast> GetAllBy(Expression<Func<NewsPodcast, bool>> selector)
    {
        var query = (await Visible()).Where(selector);

        await foreach (var item in CatalogueFeed.Read(
                           query.ToFeedIterator(),
                           ex => logger.LogError(
                               ex, "{method}: error retrieving news podcasts with selector.", nameof(GetAllBy))))
        {
            yield return item;
        }
    }

    public async IAsyncEnumerable<TProjection> GetAllBy<TProjection>(
        Expression<Func<NewsPodcast, bool>> selector,
        Expression<Func<NewsPodcast, TProjection>> projection)
    {
        var query = (await Visible()).Where(selector).Select(projection);

        await foreach (var item in CatalogueFeed.Read(
                           query.ToFeedIterator(),
                           ex => logger.LogError(
                               ex, "{method}: error retrieving projected news podcasts.", nameof(GetAllBy))))
        {
            yield return item;
        }
    }

    private async Task<IQueryable<NewsPodcast>> Visible()
    {
        var hidden = await ParentTransferVisibility.HiddenFromNewsPodcasts(transferJobs);
        return Visible(
            newsPodcastsContainer.GetItemLinqQueryable<NewsPodcast>(requestOptions: new QueryRequestOptions()),
            hidden);
    }

    internal static IQueryable<NewsPodcast> Visible(IQueryable<NewsPodcast> query, List<Guid> hidden) =>
        hidden.Count == 0 ? query : query.Where(x => !hidden.Contains(x.Id));
}
