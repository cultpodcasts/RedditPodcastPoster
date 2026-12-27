using System.Text.Json;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;

namespace RedditPodcastPoster.Persistence.Repositories;

/// <summary>
/// Splits a preview's episodes into slices that each serialize under a byte budget, so no Cosmos document nears its
/// size limit however large the catalogue is. Order is kept: concatenating the slices gives the episodes back.
/// </summary>
public static class IndexPreviewHandoffChunker
{
    public static IReadOnlyList<IReadOnlyList<Episode>> Split(
        IReadOnlyList<Episode> episodes,
        JsonSerializerOptions options,
        int maxChunkBytes = IndexPreviewHandoffChunk.MaxChunkBytes)
    {
        var chunks = new List<IReadOnlyList<Episode>>();
        var current = new List<Episode>();
        var currentBytes = 0;
        foreach (var episode in episodes)
        {
            var size = JsonSerializer.SerializeToUtf8Bytes(episode, options).Length;
            // An episode larger than the budget still gets a chunk of its own; it is never dropped.
            if (current.Count > 0 && currentBytes + size > maxChunkBytes)
            {
                chunks.Add(current);
                current = [];
                currentBytes = 0;
            }

            current.Add(episode);
            currentBytes += size;
        }

        if (current.Count > 0)
        {
            chunks.Add(current);
        }

        return chunks;
    }
}
