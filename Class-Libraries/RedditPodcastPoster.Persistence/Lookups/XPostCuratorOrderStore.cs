using System.Net;
using Microsoft.Azure.Cosmos;
using RedditPodcastPoster.Models.Social;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.Persistence.Lookups;

/// <summary>
/// The curator's X posting order lives in LookUps as a singleton partitioned by its own id (#1990), like
/// <see cref="XDailyPostSpendStore"/>. A write replaces the whole list (last writer wins; the list is a complete
/// statement of intent, so a repeat is idempotent).
/// </summary>
public sealed class XPostCuratorOrderStore(Container lookUpsContainer) : IXPostCuratorOrderStore
{
    private static readonly string Id = XPostCuratorOrder._Id.ToString();

    public async Task<XPostCuratorOrder?> Get(CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await lookUpsContainer.ReadItemAsync<XPostCuratorOrder>(
                Id, new PartitionKey(Id), cancellationToken: cancellationToken);
            return response.Resource;
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task Replace(IReadOnlyList<XPostCuratorOrderItem> items, DateTime updatedUtc,
        CancellationToken cancellationToken = default)
    {
        var doc = new XPostCuratorOrder
        {
            UpdatedUtc = updatedUtc,
            Items = items.Select((x, i) => new XPostCuratorOrderItem { Id = x.Id, Kind = x.Kind, Rank = i }).ToList()
        };
        await lookUpsContainer.UpsertItemAsync(doc, new PartitionKey(Id), cancellationToken: cancellationToken);
    }
}
