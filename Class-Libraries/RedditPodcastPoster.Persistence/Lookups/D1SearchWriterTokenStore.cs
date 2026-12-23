using System.Net;
using Microsoft.Azure.Cosmos;
using RedditPodcastPoster.Models.Search;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.Persistence.Lookups;

/// <summary>
/// The D1 search writer's shared Auth0 token lives in LookUps as a singleton partitioned by its own id (#1918).
/// One point read and one upsert per token. Never logs token values.
/// </summary>
public sealed class D1SearchWriterTokenStore(Container lookUpsContainer) : ID1SearchWriterTokenStore
{
    private static readonly string Id = D1SearchWriterToken._Id.ToString();

    public async Task<D1SearchWriterToken?> GetAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await lookUpsContainer.ReadItemAsync<D1SearchWriterToken>(
                Id, new PartitionKey(Id), cancellationToken: cancellationToken);
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task SaveAsync(D1SearchWriterToken token, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(token);
        if (token.Id != D1SearchWriterToken._Id)
        {
            throw new ArgumentException("The D1 search writer token is a singleton with a fixed id.", nameof(token));
        }

        await lookUpsContainer.UpsertItemAsync(token, new PartitionKey(Id), cancellationToken: cancellationToken);
    }
}
