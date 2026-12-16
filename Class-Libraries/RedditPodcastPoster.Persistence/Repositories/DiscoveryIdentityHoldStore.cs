using System.Net;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.Persistence.Repositories;

/// <summary>
/// Holds in the dedicated <c>DiscoveryIdentityHolds</c> container (not LookUps; id = discovery result id, partition =
/// id). Every write is an upsert that sets item <c>ttl</c> from the state
/// (<see cref="DiscoveryIdentityHold.TimeToLiveFor"/>), so no writer can persist a hold that never expires. The container
/// is small (open holds only wait for a curator), so listing open holds is a cross-partition query.
/// </summary>
public sealed class DiscoveryIdentityHoldStore(
    Container holdsContainer,
    ILogger<DiscoveryIdentityHoldStore> logger) : IDiscoveryIdentityHoldStore
{
    public async Task<DiscoveryIdentityHold?> Get(Guid discoveryResultId, CancellationToken cancellationToken = default)
    {
        var id = discoveryResultId.ToString();
        try
        {
            var response = await holdsContainer.ReadItemAsync<DiscoveryIdentityHold>(
                id, new PartitionKey(id), cancellationToken: cancellationToken);
            return response.Resource;
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<DiscoveryIdentityHold>> ListOpen(CancellationToken cancellationToken = default)
    {
        var query = new QueryDefinition(
                "SELECT * FROM c WHERE c.type = @type AND c.state = @state ORDER BY c.createdUtc")
            .WithParameter("@type", nameof(Models.Cosmos.ModelType.DiscoveryIdentityHold))
            .WithParameter("@state", nameof(DiscoveryIdentityHoldState.Open));
        var holds = new List<DiscoveryIdentityHold>();
        using var iterator = holdsContainer.GetItemQueryIterator<DiscoveryIdentityHold>(query);
        while (iterator.HasMoreResults)
        {
            var page = await iterator.ReadNextAsync(cancellationToken);
            holds.AddRange(page);
        }

        return holds;
    }

    public async Task Save(DiscoveryIdentityHold hold, CancellationToken cancellationToken = default)
    {
        // Re-asserted on every write so no writer can persist a hold that never expires.
        hold.TimeToLiveSeconds = DiscoveryIdentityHold.TimeToLiveFor(hold.State);
        try
        {
            await holdsContainer.UpsertItemAsync(
                hold, new PartitionKey(hold.Id.ToString()), cancellationToken: cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(
                ex,
                "{method}: Failed to save discovery identity hold for discovery-result '{discoveryResultId}' (state {state}).",
                nameof(Save),
                hold.Id,
                hold.State);
            throw;
        }
    }
}
