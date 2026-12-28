using System.Net;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.Persistence.Lookups;

/// <summary>
/// Merge markers in LookUps. Same rules as <see cref="ParentKindTransferLockStore"/>: create, else take over a stale
/// marker with If-Match; item <c>ttl</c> is twice the stale window.
/// </summary>
public sealed class ParentMergeLockStore(
    Container lookUpsContainer,
    ILogger<ParentMergeLockStore> logger) : IParentMergeLockStore
{
    public async Task<ParentMergeLockHandle?> TryAcquire(
        Guid parentId, Guid mergeId, DateTime nowUtc, TimeSpan staleAfter)
    {
        var marker = Marker(parentId, mergeId, Guid.NewGuid(), nowUtc, staleAfter);
        var partitionKey = Partition(parentId);

        // Two passes: a marker released between our create and our read is retried once as a fresh create.
        for (var pass = 0; pass < 2; pass++)
        {
            try
            {
                var created = await lookUpsContainer.CreateItemAsync(marker, partitionKey);
                return new ParentMergeLockHandle(parentId, mergeId, marker.AttemptId, created.ETag);
            }
            catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.Conflict)
            {
                // Held by someone; inspect it below.
            }

            try
            {
                var existing = await lookUpsContainer.ReadItemAsync<ParentMergeLock>(
                    marker.Id.ToString(), partitionKey);
                var current = existing.Resource;
                if (current.MergeId != mergeId && nowUtc - current.HeartbeatUtc < staleAfter)
                {
                    return null;
                }

                var replaced = await lookUpsContainer.ReplaceItemAsync(
                    marker,
                    marker.Id.ToString(),
                    partitionKey,
                    new ItemRequestOptions {IfMatchEtag = existing.ETag});
                return new ParentMergeLockHandle(parentId, mergeId, marker.AttemptId, replaced.ETag);
            }
            catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.PreconditionFailed)
            {
                return null;
            }
            catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
            {
                // Released in between; try a fresh create.
            }
        }

        return null;
    }

    public async Task<ParentMergeLockHandle?> Renew(
        ParentMergeLockHandle handle, DateTime nowUtc, TimeSpan staleAfter)
    {
        var marker = Marker(handle.ParentId, handle.MergeId, handle.AttemptId, nowUtc, staleAfter);
        try
        {
            var renewed = await lookUpsContainer.ReplaceItemAsync(
                marker,
                marker.Id.ToString(),
                Partition(handle.ParentId),
                new ItemRequestOptions {IfMatchEtag = handle.ETag});
            return handle with {ETag = renewed.ETag};
        }
        catch (CosmosException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.PreconditionFailed)
        {
            logger.LogWarning("Lost the merge marker of podcast '{podcastId}' ({status}).",
                handle.ParentId, ex.StatusCode);
            return null;
        }
    }

    public async Task Release(ParentMergeLockHandle handle)
    {
        try
        {
            await lookUpsContainer.DeleteItemAsync<ParentMergeLock>(
                ParentMergeLock.IdFor(handle.ParentId).ToString(),
                Partition(handle.ParentId),
                new ItemRequestOptions {IfMatchEtag = handle.ETag});
        }
        catch (Exception ex)
        {
            // The merge outcome stands; a leftover marker goes stale.
            logger.LogWarning(ex, "Failed to release the merge marker of podcast '{podcastId}'.", handle.ParentId);
        }
    }

    public async Task<ParentMergeLock?> TryGet(Guid parentId)
    {
        try
        {
            var response = await lookUpsContainer.ReadItemAsync<ParentMergeLock>(
                ParentMergeLock.IdFor(parentId).ToString(), Partition(parentId));
            return response.Resource;
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    private static PartitionKey Partition(Guid parentId) => new(ParentMergeLock.IdFor(parentId).ToString());

    private static ParentMergeLock Marker(
        Guid parentId, Guid mergeId, Guid attemptId, DateTime nowUtc, TimeSpan staleAfter) =>
        new()
        {
            Id = ParentMergeLock.IdFor(parentId),
            ParentId = parentId,
            MergeId = mergeId,
            AttemptId = attemptId,
            HeartbeatUtc = nowUtc,
            TimeToLiveSeconds = checked((int) (staleAfter.TotalSeconds * 2))
        };
}
