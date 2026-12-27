using System.Net;
using Microsoft.Azure.Cosmos;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.Persistence.Repositories;

/// <summary>
/// <c>EpisodeLookupMisses</c> container: one document per podcast, partitioned by its own id (#1558).
/// </summary>
public sealed class EpisodeLookupMissesStore(Container episodeLookupMissesContainer) : IEpisodeLookupMissesStore
{
    public async Task<EpisodeLookupMisses?> GetAsync(Guid podcastId, CancellationToken cancellationToken = default)
    {
        var id = podcastId.ToString();
        try
        {
            return await episodeLookupMissesContainer.ReadItemAsync<EpisodeLookupMisses>(
                id, new PartitionKey(id), cancellationToken: cancellationToken);
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task UpsertAsync(EpisodeLookupMisses document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Id == Guid.Empty)
        {
            throw new ArgumentException("EpisodeLookupMisses id must be the podcast Guid.", nameof(document));
        }

        var id = document.Id.ToString();
        await episodeLookupMissesContainer.UpsertItemAsync(
            document, new PartitionKey(id), cancellationToken: cancellationToken);
    }

    public async Task DeleteAsync(Guid podcastId, CancellationToken cancellationToken = default)
    {
        var id = podcastId.ToString();
        try
        {
            await episodeLookupMissesContainer.DeleteItemAsync<EpisodeLookupMisses>(
                id, new PartitionKey(id), cancellationToken: cancellationToken);
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            // Already absent — treat as success (empty after prune).
        }
    }
}
