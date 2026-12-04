using System.Net;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Providers;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.Persistence.Lookups;

/// <summary>
/// LookUps hand-off per podcast (header id = <see cref="IndexPreviewHandoff.IdFor"/>, partition = id; chunks at
/// <see cref="IndexPreviewHandoff.ChunkIdFor"/>). A save writes the chunks first and the header last, so a header that
/// exists describes a complete set; a read that finds a missing or foreign chunk treats the hand-off as absent. Every
/// document carries a TTL, so an abandoned or superseded hand-off expires on its own.
/// </summary>
public sealed class IndexPreviewHandoffStore(
    Container lookUpsContainer,
    IJsonSerializerOptionsProvider jsonSerializerOptionsProvider,
    ILogger<IndexPreviewHandoffStore> logger) : IIndexPreviewHandoffStore
{
    public async Task<DateTime> Save(
        Guid podcastId,
        IReadOnlyList<Episode> episodes,
        int newEpisodeCount,
        int ignoredEpisodeCount,
        DateTime nowUtc,
        CancellationToken cancellationToken = default)
    {
        var attemptId = Guid.NewGuid();
        var chunks = IndexPreviewHandoffChunker.Split(
            episodes, jsonSerializerOptionsProvider.GetJsonSerializerOptions());
        var previous = await ReadHeader(podcastId, cancellationToken);

        for (var index = 0; index < chunks.Count; index++)
        {
            var chunk = new IndexPreviewHandoffChunk
            {
                Id = IndexPreviewHandoff.ChunkIdFor(podcastId, index),
                PodcastId = podcastId,
                AttemptId = attemptId,
                Index = index,
                Episodes = chunks[index].ToList()
            };
            await lookUpsContainer.UpsertItemAsync(
                chunk, new PartitionKey(chunk.Id.ToString()), cancellationToken: cancellationToken);
        }

        var header = new IndexPreviewHandoff
        {
            Id = IndexPreviewHandoff.IdFor(podcastId),
            PodcastId = podcastId,
            AttemptId = attemptId,
            CreatedUtc = nowUtc,
            ExpiresUtc = nowUtc.AddSeconds(IndexPreviewHandoff.LifetimeSeconds),
            NewEpisodeCount = newEpisodeCount,
            IgnoredEpisodeCount = ignoredEpisodeCount,
            EpisodeCount = episodes.Count,
            ChunkCount = chunks.Count
        };
        await lookUpsContainer.UpsertItemAsync(
            header, new PartitionKey(header.Id.ToString()), cancellationToken: cancellationToken);

        // A longer earlier hand-off leaves chunks beyond this one's; nothing reads them (the header bounds the
        // count), and they expire with their TTL. Remove them now to keep LookUps tidy.
        if (previous is not null && previous.ChunkCount > chunks.Count)
        {
            await DeleteChunks(podcastId, chunks.Count, previous.ChunkCount, cancellationToken);
        }

        logger.LogInformation(
            "{method}: Kept {episodeCount} previewed episode(s) in {chunkCount} chunk(s) for podcast '{podcastId}' until {expiresUtc:O}.",
            nameof(Save), episodes.Count, chunks.Count, podcastId, header.ExpiresUtc);
        return header.ExpiresUtc;
    }

    public async Task<IndexPreviewHandoffSnapshot?> TryGet(
        Guid podcastId,
        DateTime nowUtc,
        CancellationToken cancellationToken = default)
    {
        var header = await ReadHeader(podcastId, cancellationToken);
        if (header is null)
        {
            return null;
        }

        if (header.ExpiresUtc <= nowUtc)
        {
            // Cosmos TTL removes it soon; do not serve it meanwhile.
            return null;
        }

        var episodes = new List<Episode>(header.EpisodeCount);
        for (var index = 0; index < header.ChunkCount; index++)
        {
            var chunkId = IndexPreviewHandoff.ChunkIdFor(podcastId, index);
            IndexPreviewHandoffChunk chunk;
            try
            {
                chunk = await lookUpsContainer.ReadItemAsync<IndexPreviewHandoffChunk>(
                    chunkId.ToString(), new PartitionKey(chunkId.ToString()), cancellationToken: cancellationToken);
            }
            catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
            {
                logger.LogWarning(
                    "{method}: Preview hand-off of podcast '{podcastId}' is missing chunk {index}; ignoring it.",
                    nameof(TryGet), podcastId, index);
                return null;
            }

            if (chunk.AttemptId != header.AttemptId)
            {
                logger.LogWarning(
                    "{method}: Preview hand-off of podcast '{podcastId}' has chunk {index} from another preview; ignoring it.",
                    nameof(TryGet), podcastId, index);
                return null;
            }

            episodes.AddRange(chunk.Episodes);
        }

        if (episodes.Count != header.EpisodeCount)
        {
            logger.LogWarning(
                "{method}: Preview hand-off of podcast '{podcastId}' holds {actual} episode(s), expected {expected}; ignoring it.",
                nameof(TryGet), podcastId, episodes.Count, header.EpisodeCount);
            return null;
        }

        return new IndexPreviewHandoffSnapshot(
            podcastId,
            header.CreatedUtc,
            header.ExpiresUtc,
            header.NewEpisodeCount,
            header.IgnoredEpisodeCount,
            episodes);
    }

    public async Task Delete(Guid podcastId, CancellationToken cancellationToken = default)
    {
        var header = await ReadHeader(podcastId, cancellationToken);
        if (header is null)
        {
            return;
        }

        // Header first: once it is gone no reader finds a hand-off, whatever happens to the chunks.
        var headerId = header.Id.ToString();
        await DeleteQuietly(headerId, cancellationToken);
        await DeleteChunks(podcastId, 0, header.ChunkCount, cancellationToken);
    }

    private async Task DeleteChunks(Guid podcastId, int from, int to, CancellationToken cancellationToken)
    {
        for (var index = from; index < to; index++)
        {
            await DeleteQuietly(IndexPreviewHandoff.ChunkIdFor(podcastId, index).ToString(), cancellationToken);
        }
    }

    private async Task DeleteQuietly(string id, CancellationToken cancellationToken)
    {
        try
        {
            await lookUpsContainer.DeleteItemAsync<object>(
                id, new PartitionKey(id), cancellationToken: cancellationToken);
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            // Already gone (expired or deleted).
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The TTL removes what a failed delete leaves.
            logger.LogWarning(ex, "{method}: Failed to delete preview hand-off document '{id}'.", nameof(DeleteQuietly), id);
        }
    }

    private async Task<IndexPreviewHandoff?> ReadHeader(Guid podcastId, CancellationToken cancellationToken)
    {
        var id = IndexPreviewHandoff.IdFor(podcastId).ToString();
        try
        {
            return (await lookUpsContainer.ReadItemAsync<IndexPreviewHandoff>(
                id, new PartitionKey(id), cancellationToken: cancellationToken)).Resource;
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }
}
