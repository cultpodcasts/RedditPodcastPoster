using System.Net;
using Microsoft.Azure.Cosmos;
using Microsoft.Azure.Cosmos.Linq;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Search;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.Persistence.Lookups;

/// <summary>
/// The D1 push-retry items (#1709) live in the <c>LookUps</c> container, one item per failed (operation, document),
/// each partitioned by its own id like the other LookUps items. Reads and writes are by id. Queries are bounded: the
/// due set is taken with a top-N, and the counts are server-side counts, so the queue is never read whole.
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
            var response = await lookUpsContainer.ReadItemAsync<D1SearchPushRetry>(
                id, new PartitionKey(id), cancellationToken: cancellationToken);
            var item = response.Resource;
            item.ETag = response.ETag;
            return item;
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<bool> SaveAsync(D1SearchPushRetry record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        var id = record.Id.ToString();
        var partition = new PartitionKey(id);
        try
        {
            if (string.IsNullOrEmpty(record.ETag))
            {
                // A new queue item: the create fails if another writer created it first.
                await lookUpsContainer.CreateItemAsync(record, partition, cancellationToken: cancellationToken);
            }
            else
            {
                await lookUpsContainer.ReplaceItemAsync(
                    record,
                    id,
                    partition,
                    new ItemRequestOptions { IfMatchEtag = record.ETag },
                    cancellationToken);
            }

            return true;
        }
        catch (CosmosException ex) when (ex.StatusCode is HttpStatusCode.PreconditionFailed
                                             or HttpStatusCode.Conflict
                                             or HttpStatusCode.NotFound)
        {
            // Changed, created or removed since it was read: the caller re-reads and decides again.
            return false;
        }
    }

    public async Task<bool> DeleteIfUnchangedAsync(D1SearchPushRetry record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (string.IsNullOrEmpty(record.ETag))
        {
            throw new ArgumentException(
                "The queued push must carry the ETag it was read with, so the delete cannot remove a newer item.",
                nameof(record));
        }

        var id = record.Id.ToString();
        try
        {
            await lookUpsContainer.DeleteItemAsync<D1SearchPushRetry>(
                id,
                new PartitionKey(id),
                new ItemRequestOptions { IfMatchEtag = record.ETag },
                cancellationToken);
            return true;
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            // Already gone: nothing to clear.
            return true;
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.PreconditionFailed)
        {
            // Re-queued by a later failure since it was read: the newer item stays queued.
            return false;
        }
    }

    public Task<IReadOnlyList<D1SearchPushRetry>> ListDueAsync(DateTime nowUtc, int maxCount, CancellationToken cancellationToken = default)
    {
        var pending = D1SearchPushRetryStatus.Pending;
        var query = Queryable()
            .Where(x => x.Status == pending && x.NextAttemptUtc <= nowUtc)
            .OrderBy(x => x.NextAttemptUtc)
            .Take(maxCount);
        return ReadAll(query, cancellationToken);
    }

    public async Task<int> CountAsync(D1SearchPushRetryStatus status, CancellationToken cancellationToken = default)
    {
        var response = await Queryable().Where(x => x.Status == status).CountAsync(cancellationToken);
        return response.Resource;
    }

    public Task<IReadOnlyList<D1SearchPushRetry>> ListPendingFailedBeforeAsync(DateTime cutoffUtc, int maxCount, CancellationToken cancellationToken = default)
    {
        var pending = D1SearchPushRetryStatus.Pending;
        var query = Queryable()
            .Where(x => x.Status == pending && x.FirstFailedUtc <= cutoffUtc)
            .OrderBy(x => x.FirstFailedUtc)
            .Take(maxCount);
        return ReadAll(query, cancellationToken);
    }

    public Task<IReadOnlyList<D1SearchPushRetry>> ListAbandonedFailedBeforeAsync(DateTime cutoffUtc, int maxCount, CancellationToken cancellationToken = default)
    {
        var abandoned = D1SearchPushRetryStatus.Abandoned;
        var query = Queryable()
            .Where(x => x.Status == abandoned && x.LastFailedUtc <= cutoffUtc)
            .OrderBy(x => x.LastFailedUtc)
            .Take(maxCount);
        return ReadAll(query, cancellationToken);
    }

    private IQueryable<D1SearchPushRetry> Queryable() =>
        lookUpsContainer
            .GetItemLinqQueryable<D1SearchPushRetry>()
            .Where(x => x.ModelType == ModelType.D1SearchPushRetry);

    private static async Task<IReadOnlyList<D1SearchPushRetry>> ReadAll(
        IQueryable<D1SearchPushRetry> query,
        CancellationToken cancellationToken)
    {
        var results = new List<D1SearchPushRetry>();
        var iterator = query.ToFeedIterator();
        while (iterator.HasMoreResults)
        {
            results.AddRange(await iterator.ReadNextAsync(cancellationToken));
        }

        return results;
    }
}
