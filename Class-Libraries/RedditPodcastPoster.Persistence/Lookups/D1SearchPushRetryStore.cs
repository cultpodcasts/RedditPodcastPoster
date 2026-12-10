using System.Net;
using Microsoft.Azure.Cosmos;
using Microsoft.Azure.Cosmos.Linq;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Search;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.Persistence.Lookups;

/// <summary>
/// The D1 push-retry items (#1709) live in the <c>LookUps</c> container, one item per failed (operation, document),
/// each partitioned by its own id like the other LookUps items. Reads and writes are by id; only <see cref="ListAsync"/>
/// queries, by <see cref="ModelType.D1SearchPushRetry"/>.
/// </summary>
public sealed class D1SearchPushRetryStore(Container lookUpsContainer) : ID1SearchPushRetryStore
{
    public async Task<D1SearchPushRetry?> GetAsync(
        string operation,
        string documentId,
        CancellationToken cancellationToken = default)
    {
        var id = D1SearchPushRetry.CreateId(operation, documentId).ToString();
        try
        {
            return await lookUpsContainer.ReadItemAsync<D1SearchPushRetry>(
                id, new PartitionKey(id), cancellationToken: cancellationToken);
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task SaveAsync(D1SearchPushRetry record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        var id = record.Id.ToString();
        await lookUpsContainer.UpsertItemAsync(record, new PartitionKey(id), cancellationToken: cancellationToken);
    }

    public async Task DeleteAsync(string operation, string documentId, CancellationToken cancellationToken = default)
    {
        var id = D1SearchPushRetry.CreateId(operation, documentId).ToString();
        try
        {
            await lookUpsContainer.DeleteItemAsync<D1SearchPushRetry>(
                id, new PartitionKey(id), cancellationToken: cancellationToken);
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            // Already gone: nothing to clear.
        }
    }

    public async Task<IReadOnlyList<D1SearchPushRetry>> ListAsync(CancellationToken cancellationToken = default)
    {
        var query = lookUpsContainer
            .GetItemLinqQueryable<D1SearchPushRetry>(requestOptions: new QueryRequestOptions())
            .Where(x => x.ModelType == ModelType.D1SearchPushRetry);

        var results = new List<D1SearchPushRetry>();
        var iterator = query.ToFeedIterator();
        while (iterator.HasMoreResults)
        {
            var page = await iterator.ReadNextAsync(cancellationToken);
            results.AddRange(page);
        }

        return results;
    }
}
