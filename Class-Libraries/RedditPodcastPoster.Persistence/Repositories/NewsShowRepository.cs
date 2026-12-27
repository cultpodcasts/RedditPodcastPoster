using System.Linq.Expressions;
using Microsoft.Azure.Cosmos;
using Microsoft.Azure.Cosmos.Linq;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

using RedditPodcastPoster.Persistence.Writes;

namespace RedditPodcastPoster.Persistence.Repositories;

public class NewsShowRepository(
    Container newsShowsContainer,
    ILogger<NewsShowRepository> logger,
    IFileKeyClaimStore fileKeyClaims)
    : INewsShowRepository
{
    public async Task<NewsShow?> GetNewsShow(Guid newsShowId)
    {
        try
        {
            return await newsShowsContainer.ReadItemAsync<NewsShow>(
                newsShowId.ToString(),
                new PartitionKey(newsShowId.ToString()));
        }
        catch (CosmosException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task Save(NewsShow show)
    {
        var partitionKey = new PartitionKey(show.Id.ToString());
        var stored = await StoredDocument.Read(newsShowsContainer, show.Id.ToString(), partitionKey);
        if (!StoredDocument.Matches(stored, show))
        {
            await newsShowsContainer.UpsertItemAsync(show, partitionKey);
        }

        await fileKeyClaims.Acknowledge(show.FileKey);
    }

    public Task<bool> PatchIndexerState(Guid newsShowId, CatalogueParentIndexerPatch patch) =>
        CatalogueParentIndexerPatchOperations.Apply(newsShowsContainer, newsShowId, patch);

    public Task<bool> PatchAdditionalYouTubeChannelFlags(
        Guid newsShowId,
        IReadOnlyList<AdditionalYouTubeChannel> channels) =>
        NewsOrganisationAdditionalYouTubeChannelsPatchOperations.Apply(newsShowsContainer, newsShowId, channels);

    public Task<bool> PatchNewsOrganisationName(Guid newsShowId, string newsOrganisationName) =>
        NewsShowOrganisationNamePatchOperations.Apply(newsShowsContainer, newsShowId, newsOrganisationName);

    public Task<bool> PatchRename(Guid newsShowId, string name, string fileKey) =>
        NewsShowRenamePatchOperations.Apply(newsShowsContainer, newsShowId, name, fileKey);

    public Task<bool> RaiseLatestReleased(Guid newsShowId, DateTime latestReleased) =>
        CatalogueParentIndexerPatchOperations.RaiseLatestReleased(newsShowsContainer, newsShowId, latestReleased);

    public async Task Delete(Guid newsShowId)
    {
        try
        {
            await newsShowsContainer.DeleteItemAsync<NewsShow>(
                newsShowId.ToString(),
                new PartitionKey(newsShowId.ToString()));
        }
        catch (CosmosException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            // idempotent delete
        }
    }

    public Task<int> Count()
    {
        var iterator = newsShowsContainer.GetItemQueryIterator<int>(
            new QueryDefinition("SELECT VALUE COUNT(1) FROM c"));

        return CatalogueFeed.Count(
            iterator,
            ex => logger.LogError(ex, "{method}: error counting news shows.", nameof(Count)));
    }

    public Task<int> CountByNewsOrganisationId(Guid newsOrganisationId)
    {
        var iterator = newsShowsContainer.GetItemQueryIterator<int>(
            new QueryDefinition("SELECT VALUE COUNT(1) FROM c WHERE c.newsOrganisationId = @orgId")
                .WithParameter("@orgId", newsOrganisationId.ToString()));

        return CatalogueFeed.Count(
            iterator,
            ex => logger.LogError(
                ex,
                "{method}: error counting news shows by org-id '{OrgId}'.",
                nameof(CountByNewsOrganisationId),
                newsOrganisationId));
    }

    public IAsyncEnumerable<NewsShow> GetByNewsOrganisationId(Guid newsOrganisationId) =>
        GetAllBy(x => x.NewsOrganisationId == newsOrganisationId);

    public IAsyncEnumerable<NewsShow> GetAll()
    {
        var query = newsShowsContainer
            .GetItemLinqQueryable<NewsShow>(requestOptions: new QueryRequestOptions())
            .AsQueryable();

        return CatalogueFeed.Read(
            query.ToFeedIterator(),
            ex => logger.LogError(ex, "{method}: error retrieving news shows.", nameof(GetAll)));
    }

    public async Task<NewsShow?> GetBy(Expression<Func<NewsShow, bool>> selector)
    {
        var query = newsShowsContainer
            .GetItemLinqQueryable<NewsShow>(requestOptions: new QueryRequestOptions())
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

    public IAsyncEnumerable<NewsShow> GetAllBy(Expression<Func<NewsShow, bool>> selector)
    {
        var query = newsShowsContainer
            .GetItemLinqQueryable<NewsShow>(requestOptions: new QueryRequestOptions())
            .Where(selector);

        return CatalogueFeed.Read(
            query.ToFeedIterator(),
            ex => logger.LogError(ex, "{method}: error retrieving news shows with selector.", nameof(GetAllBy)));
    }

    public IAsyncEnumerable<TProjection> GetAllBy<TProjection>(
        Expression<Func<NewsShow, bool>> selector,
        Expression<Func<NewsShow, TProjection>> projection)
    {
        var query = newsShowsContainer
            .GetItemLinqQueryable<NewsShow>(requestOptions: new QueryRequestOptions())
            .Where(selector)
            .Select(projection);

        return CatalogueFeed.Read(
            query.ToFeedIterator(),
            ex => logger.LogError(ex, "{method}: error retrieving projected news shows.", nameof(GetAllBy)));
    }
}
