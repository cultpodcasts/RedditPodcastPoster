using System.Net;
using System.Runtime.CompilerServices;
using Microsoft.Azure.Cosmos;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.Persistence.Repositories;

/// <summary>Rows in <c>ParentMergeBackups</c> (partition = merge id, id = the saved row's id).</summary>
public sealed class ParentMergeBackupStore(Container backupsContainer) : IParentMergeBackupStore
{
    public async Task<bool> TryCreate(ParentMergeBackup row)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(row.MergeId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(row.Id, Guid.Empty);
        if (row.Document is null)
        {
            throw new ArgumentException("A backup row needs the stored document.", nameof(row));
        }

        row.TimeToLiveSeconds = ParentMergeBackup.DefaultTimeToLiveSeconds;
        try
        {
            await backupsContainer.CreateItemAsync(row, Partition(row.MergeId));
            return true;
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.Conflict)
        {
            return false;
        }
    }

    public async Task<ParentMergeBackup?> Get(Guid mergeId, Guid itemId)
    {
        try
        {
            var response = await backupsContainer.ReadItemAsync<ParentMergeBackup>(
                itemId.ToString(), Partition(mergeId));
            return response.Resource;
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public IAsyncEnumerable<ParentMergeBackup> GetByMerge(Guid mergeId) =>
        Query(new QueryRequestOptions {PartitionKey = Partition(mergeId)});

    public async Task RecordOutcome(Guid mergeId, Guid itemId, ParentMergeOutcome outcome)
    {
        var row = await Get(mergeId, itemId)
                  ?? throw new InvalidOperationException($"No saved row '{itemId}' for merge '{mergeId}'.");
        row.Outcome = outcome;
        row.TimeToLiveSeconds = ParentMergeBackup.DefaultTimeToLiveSeconds;
        await backupsContainer.UpsertItemAsync(row, Partition(mergeId));
    }

    public async Task<int> Count()
    {
        using var iterator = backupsContainer.GetItemQueryIterator<int>(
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

    public IAsyncEnumerable<ParentMergeBackup> GetAll() => Query(null);

    private static PartitionKey Partition(Guid mergeId) => new(mergeId.ToString());

    private async IAsyncEnumerable<ParentMergeBackup> Query(
        QueryRequestOptions? options,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var iterator = backupsContainer.GetItemQueryIterator<ParentMergeBackup>(
            new QueryDefinition("SELECT * FROM c"), requestOptions: options);
        while (iterator.HasMoreResults)
        {
            foreach (var row in await iterator.ReadNextAsync(cancellationToken))
            {
                yield return row;
            }
        }
    }
}
