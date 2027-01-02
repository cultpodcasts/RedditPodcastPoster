using System.Net;
using System.Runtime.CompilerServices;
using Microsoft.Azure.Cosmos;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.LateUploads;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.Persistence.Repositories;

/// <summary>
/// Held late uploads in the <c>LateUploadHolds</c> container (partition = id). The container holds few items, so
/// listing the undecided ones is a cross-partition query.
/// </summary>
public sealed class LateUploadHoldStore(Container holdsContainer) : ILateUploadHoldStore
{
    public async Task<LateUploadHold?> Get(Guid holdId, CancellationToken cancellationToken = default)
    {
        var id = holdId.ToString();
        try
        {
            var response = await holdsContainer.ReadItemAsync<LateUploadHold>(
                id, new PartitionKey(id), cancellationToken: cancellationToken);
            return response.Resource;
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<LateUploadHold>> ListUndecided(CancellationToken cancellationToken = default)
    {
        var query = new QueryDefinition(
                "SELECT * FROM c WHERE c.type = @type AND c.state != @decided ORDER BY c.createdUtc")
            .WithParameter("@type", nameof(ModelType.LateUploadHold))
            .WithParameter("@decided", nameof(LateUploadHoldState.Decided));
        var holds = new List<LateUploadHold>();
        await foreach (var hold in Query(query, cancellationToken))
        {
            holds.Add(hold);
        }

        return holds;
    }

    public async Task Save(LateUploadHold hold, CancellationToken cancellationToken = default)
    {
        hold.TimeToLiveSeconds = LateUploadHold.TimeToLiveFor(hold);
        var response = await holdsContainer.UpsertItemAsync(
            hold, new PartitionKey(hold.Id.ToString()), cancellationToken: cancellationToken);
        hold.ETag = response.ETag;
    }

    public async Task<bool> TryReplace(LateUploadHold hold, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hold.ETag);
        hold.TimeToLiveSeconds = LateUploadHold.TimeToLiveFor(hold);
        var id = hold.Id.ToString();
        try
        {
            var response = await holdsContainer.ReplaceItemAsync(hold, id, new PartitionKey(id),
                new ItemRequestOptions { IfMatchEtag = hold.ETag }, cancellationToken);
            hold.ETag = response.ETag;
            return true;
        }
        catch (CosmosException ex) when (ex.StatusCode is HttpStatusCode.PreconditionFailed or HttpStatusCode.NotFound)
        {
            return false;
        }
    }

    public async Task<int> Count()
    {
        using var iterator = holdsContainer.GetItemQueryIterator<int>(
            new QueryDefinition("SELECT VALUE COUNT(1) FROM c"));
        var total = 0;
        while (iterator.HasMoreResults)
        {
            foreach (var count in await iterator.ReadNextAsync())
            {
                total += count;
            }
        }

        return total;
    }

    public IAsyncEnumerable<LateUploadHold> GetAll() => Query(new QueryDefinition("SELECT * FROM c"));

    private async IAsyncEnumerable<LateUploadHold> Query(
        QueryDefinition query,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var iterator = holdsContainer.GetItemQueryIterator<LateUploadHold>(query);
        while (iterator.HasMoreResults)
        {
            foreach (var hold in await iterator.ReadNextAsync(cancellationToken))
            {
                yield return hold;
            }
        }
    }
}
