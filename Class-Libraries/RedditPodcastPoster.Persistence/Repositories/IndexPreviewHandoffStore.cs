using System.Net;
using System.Text.Json;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Providers;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.Persistence.Repositories;

/// <summary>
/// Dedicated <c>IndexPreviewHandoffs</c> Cosmos container store per podcast (header id =
/// <see cref="IndexPreviewHandoff.IdFor"/>, partition = id; chunks at <see cref="IndexPreviewHandoff.ChunkIdFor"/>).
/// A save writes the chunks first and the header last, so a header that exists describes a complete set; a read that
/// finds a missing or foreign chunk treats the hand-off as absent. Every document carries a 10-minute Cosmos TTL
/// (<see cref="IndexPreviewHandoff.LifetimeSeconds"/>), so an abandoned or superseded hand-off expires on its own.
/// Deletions are scoped to the attempt id and checked with If-Match on the header and chunk etags so a stale caller
/// never removes a newer preview's documents.
/// </summary>
public sealed class IndexPreviewHandoffStore : IIndexPreviewHandoffStore
{
    private readonly Container _container;
    private readonly JsonSerializerOptions _jsonSerializerOptions;
    private readonly ILogger<IndexPreviewHandoffStore> _logger;
    private readonly int _maxChunkBytes;

    public IndexPreviewHandoffStore(
        Container indexPreviewHandoffsContainer,
        IJsonSerializerOptionsProvider jsonSerializerOptionsProvider,
        ILogger<IndexPreviewHandoffStore> logger)
        : this(indexPreviewHandoffsContainer, jsonSerializerOptionsProvider, logger, IndexPreviewHandoffChunk.MaxChunkBytes)
    {
    }

    internal IndexPreviewHandoffStore(
        Container indexPreviewHandoffsContainer,
        IJsonSerializerOptionsProvider jsonSerializerOptionsProvider,
        ILogger<IndexPreviewHandoffStore> logger,
        int maxChunkBytes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxChunkBytes, 0);
        _container = indexPreviewHandoffsContainer;
        _jsonSerializerOptions = jsonSerializerOptionsProvider.GetJsonSerializerOptions();
        _logger = logger;
        _maxChunkBytes = maxChunkBytes;
    }

    public async Task<DateTime> Save(
        Guid podcastId,
        IReadOnlyList<Episode> episodes,
        int newEpisodeCount,
        int ignoredEpisodeCount,
        DateTime nowUtc,
        CancellationToken cancellationToken = default)
    {
        var attemptId = Guid.NewGuid();
        var chunks = IndexPreviewHandoffChunker.Split(episodes, _jsonSerializerOptions, _maxChunkBytes);
        var previous = await ReadHeaderResponse(podcastId, cancellationToken);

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
            await _container.UpsertItemAsync(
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
        await _container.UpsertItemAsync(
            header, new PartitionKey(header.Id.ToString()), cancellationToken: cancellationToken);

        // A longer earlier hand-off leaves chunks beyond this one's; nothing reads them (the header bounds the
        // count), and they expire with their TTL. Remove only chunks still owned by the superseded attempt while our
        // header remains current, so a concurrent larger preview's chunks are never removed.
        if (previous is not null &&
            previous.Resource.PodcastId == podcastId &&
            previous.Resource.ChunkCount > chunks.Count)
        {
            var currentHeader = await ReadHeaderResponse(podcastId, cancellationToken);
            if (currentHeader?.Resource.AttemptId == attemptId)
            {
                await DeleteChunksIfOwned(
                    podcastId,
                    chunks.Count,
                    previous.Resource.ChunkCount,
                    previous.Resource.AttemptId,
                    cancellationToken);
            }
        }

        _logger.LogInformation(
            "{method}: Kept {episodeCount} previewed episode(s) in {chunkCount} chunk(s) for podcast '{podcastId}' until {expiresUtc:O}.",
            nameof(Save), episodes.Count, chunks.Count, podcastId, header.ExpiresUtc);
        return header.ExpiresUtc;
    }

    public async Task<IndexPreviewHandoffSnapshot?> TryGet(
        Guid podcastId,
        DateTime nowUtc,
        CancellationToken cancellationToken = default)
    {
        var headerResponse = await ReadHeaderResponse(podcastId, cancellationToken);
        if (headerResponse is null)
        {
            return null;
        }

        var header = headerResponse.Resource;
        if (header.ExpiresUtc <= nowUtc)
        {
            // Cosmos TTL deletion is eventual; do not serve an expired snapshot meanwhile.
            return null;
        }

        if (header.PodcastId != podcastId || header.ChunkCount < 0 || header.EpisodeCount < 0)
        {
            _logger.LogWarning(
                "{method}: Preview hand-off header of podcast '{podcastId}' is invalid (podcastId={headerPodcastId}, chunkCount={chunkCount}, episodeCount={episodeCount}); ignoring it.",
                nameof(TryGet), podcastId, header.PodcastId, header.ChunkCount, header.EpisodeCount);
            return null;
        }

        var episodes = new List<Episode>(header.EpisodeCount);
        for (var index = 0; index < header.ChunkCount; index++)
        {
            var chunkId = IndexPreviewHandoff.ChunkIdFor(podcastId, index);
            IndexPreviewHandoffChunk chunk;
            try
            {
                chunk = await _container.ReadItemAsync<IndexPreviewHandoffChunk>(
                    chunkId.ToString(), new PartitionKey(chunkId.ToString()), cancellationToken: cancellationToken);
            }
            catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
            {
                _logger.LogWarning(
                    "{method}: Preview hand-off of podcast '{podcastId}' is missing chunk {index}; ignoring it.",
                    nameof(TryGet), podcastId, index);
                return null;
            }

            if (chunk.AttemptId != header.AttemptId ||
                chunk.PodcastId != podcastId ||
                chunk.Index != index ||
                chunk.Episodes is null)
            {
                _logger.LogWarning(
                    "{method}: Preview hand-off of podcast '{podcastId}' has mismatched chunk {index} (podcastId={chunkPodcastId}, chunkIndex={chunkIndex}, sameAttempt={sameAttempt}); ignoring it.",
                    nameof(TryGet),
                    podcastId,
                    index,
                    chunk.PodcastId,
                    chunk.Index,
                    chunk.AttemptId == header.AttemptId);
                return null;
            }

            episodes.AddRange(chunk.Episodes);
        }

        if (episodes.Count != header.EpisodeCount)
        {
            _logger.LogWarning(
                "{method}: Preview hand-off of podcast '{podcastId}' holds {actual} episode(s), expected {expected}; ignoring it.",
                nameof(TryGet), podcastId, episodes.Count, header.EpisodeCount);
            return null;
        }

        return new IndexPreviewHandoffSnapshot(
            podcastId,
            header.AttemptId,
            header.CreatedUtc,
            header.ExpiresUtc,
            header.NewEpisodeCount,
            header.IgnoredEpisodeCount,
            episodes,
            headerResponse.ETag);
    }

    public async Task<IndexPreviewHandoffHeader?> Peek(
        Guid podcastId,
        DateTime nowUtc,
        CancellationToken cancellationToken = default)
    {
        var headerResponse = await ReadHeaderResponse(podcastId, cancellationToken);
        var header = headerResponse?.Resource;
        if (header is null || header.PodcastId != podcastId || header.ExpiresUtc <= nowUtc)
        {
            return null;
        }

        return new IndexPreviewHandoffHeader(
            podcastId,
            header.AttemptId,
            header.CreatedUtc,
            header.ExpiresUtc,
            header.NewEpisodeCount,
            header.IgnoredEpisodeCount,
            header.EpisodeCount);
    }

    public async Task<DateTime?> Retain(
        Guid podcastId,
        Guid expectedAttemptId,
        DateTime nowUtc,
        TimeSpan lifetime,
        CancellationToken cancellationToken = default)
    {
        var headerResponse = await ReadHeaderResponse(podcastId, cancellationToken);
        if (headerResponse is null)
        {
            return null;
        }

        var header = headerResponse.Resource;
        var newExpiresUtc = nowUtc.Add(lifetime);
        if (header.AttemptId != expectedAttemptId || header.ExpiresUtc <= nowUtc || header.PodcastId != podcastId)
        {
            return null;
        }

        if (newExpiresUtc <= header.ExpiresUtc)
        {
            return header.ExpiresUtc;
        }

        var ttlSeconds = (int)Math.Ceiling(lifetime.TotalSeconds);
        // Chunks first and the header last, as Save does: a header that is retained describes chunks that outlive it.
        for (var index = 0; index < header.ChunkCount; index++)
        {
            var chunkId = IndexPreviewHandoff.ChunkIdFor(podcastId, index).ToString();
            try
            {
                var chunkResponse = await _container.ReadItemAsync<IndexPreviewHandoffChunk>(
                    chunkId, new PartitionKey(chunkId), cancellationToken: cancellationToken);
                if (chunkResponse.Resource.AttemptId != expectedAttemptId)
                {
                    return null;
                }

                chunkResponse.Resource.TimeToLiveSeconds = ttlSeconds;
                await _container.UpsertItemAsync(
                    chunkResponse.Resource,
                    new PartitionKey(chunkId),
                    new ItemRequestOptions { IfMatchEtag = chunkResponse.ETag },
                    cancellationToken);
            }
            catch (CosmosException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.PreconditionFailed)
            {
                return null;
            }
        }

        header.ExpiresUtc = newExpiresUtc;
        header.TimeToLiveSeconds = ttlSeconds;
        try
        {
            await _container.UpsertItemAsync(
                header,
                new PartitionKey(header.Id.ToString()),
                new ItemRequestOptions { IfMatchEtag = headerResponse.ETag },
                cancellationToken);
        }
        catch (CosmosException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.PreconditionFailed)
        {
            return null;
        }

        _logger.LogInformation(
            "{method}: Retained the preview hand-off of podcast '{podcastId}' until {expiresUtc:O}.",
            nameof(Retain), podcastId, newExpiresUtc);
        return newExpiresUtc;
    }

    public async Task Delete(
        Guid podcastId,
        Guid expectedAttemptId,
        CancellationToken cancellationToken = default)
    {
        var headerResponse = await ReadHeaderResponse(podcastId, cancellationToken);
        if (headerResponse is null)
        {
            return;
        }

        var header = headerResponse.Resource;
        if (header.AttemptId != expectedAttemptId)
        {
            _logger.LogInformation(
                "{method}: Preview hand-off of podcast '{podcastId}' now belongs to attempt '{actualAttemptId}' (expected '{expectedAttemptId}'); leaving it intact.",
                nameof(Delete), podcastId, header.AttemptId, expectedAttemptId);
            return;
        }

        // Header first with If-Match on its ETag: if a newer preview replaced it meanwhile, abort and leave its chunks.
        var headerId = header.Id.ToString();
        if (!await DeleteHeaderIfMatch(headerId, headerResponse.ETag, cancellationToken))
        {
            return;
        }

        if (header.ChunkCount > 0)
        {
            await DeleteChunksIfOwned(podcastId, 0, header.ChunkCount, expectedAttemptId, cancellationToken);
        }
    }

    private async Task<bool> DeleteHeaderIfMatch(string id, string? etag, CancellationToken cancellationToken)
    {
        try
        {
            await _container.DeleteItemAsync<object>(
                id,
                new PartitionKey(id),
                new ItemRequestOptions { IfMatchEtag = etag },
                cancellationToken);
            return true;
        }
        catch (CosmosException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.PreconditionFailed)
        {
            // Already gone or replaced by a newer preview attempt.
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The TTL removes what a failed delete leaves.
            _logger.LogWarning(ex, "{method}: Failed to delete preview hand-off header '{id}'.", nameof(DeleteHeaderIfMatch), id);
            return false;
        }
    }

    private async Task DeleteChunksIfOwned(
        Guid podcastId,
        int from,
        int to,
        Guid expectedAttemptId,
        CancellationToken cancellationToken)
    {
        for (var index = from; index < to; index++)
        {
            await DeleteChunkIfOwned(podcastId, index, expectedAttemptId, cancellationToken);
        }
    }

    private async Task DeleteChunkIfOwned(
        Guid podcastId,
        int index,
        Guid expectedAttemptId,
        CancellationToken cancellationToken)
    {
        var chunkId = IndexPreviewHandoff.ChunkIdFor(podcastId, index).ToString();
        var partitionKey = new PartitionKey(chunkId);
        try
        {
            var chunk = await _container.ReadItemAsync<IndexPreviewHandoffChunk>(
                chunkId, partitionKey, cancellationToken: cancellationToken);
            if (chunk.Resource.AttemptId != expectedAttemptId)
            {
                return;
            }

            await _container.DeleteItemAsync<object>(
                chunkId,
                partitionKey,
                new ItemRequestOptions { IfMatchEtag = chunk.ETag },
                cancellationToken);
        }
        catch (CosmosException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.PreconditionFailed)
        {
            // Already gone, expired, or overwritten by a newer preview attempt.
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The TTL removes what a failed delete leaves.
            _logger.LogWarning(ex, "{method}: Failed to delete preview hand-off chunk '{id}'.", nameof(DeleteChunkIfOwned), chunkId);
        }
    }

    private async Task<ItemResponse<IndexPreviewHandoff>?> ReadHeaderResponse(
        Guid podcastId,
        CancellationToken cancellationToken)
    {
        var id = IndexPreviewHandoff.IdFor(podcastId).ToString();
        try
        {
            return await _container.ReadItemAsync<IndexPreviewHandoff>(
                id, new PartitionKey(id), cancellationToken: cancellationToken);
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }
}
