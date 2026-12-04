using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Episodes;

namespace RedditPodcastPoster.Models.Catalogue;

/// <summary>
/// One slice of the episodes a backlog-index preview found (see <see cref="IndexPreviewHandoff"/>). A slice is capped
/// well under the Cosmos document size limit, so a large catalogue spans several chunks. Its id is
/// <see cref="IndexPreviewHandoff.ChunkIdFor"/>; <see cref="AttemptId"/> must match the header's, so a chunk left by an
/// earlier preview is never read as part of a newer one.
/// </summary>
[CosmosSelector(ModelType.IndexPreviewHandoffChunk)]
public sealed class IndexPreviewHandoffChunk : CosmosSelector, IFileKeyed
{
    /// <summary>Serialized-size budget of one chunk's episodes (UTF-8 bytes); the Cosmos document limit is 2 MB.</summary>
    public const int MaxChunkBytes = 256 * 1024;

    public IndexPreviewHandoffChunk()
    {
        ModelType = ModelType.IndexPreviewHandoffChunk;
    }

    [JsonPropertyName("podcastId")]
    [JsonPropertyOrder(10)]
    public Guid PodcastId { get; set; }

    [JsonPropertyName("attemptId")]
    [JsonPropertyOrder(11)]
    public Guid AttemptId { get; set; }

    [JsonPropertyName("index")]
    [JsonPropertyOrder(12)]
    public int Index { get; set; }

    [JsonPropertyName("episodes")]
    [JsonPropertyOrder(13)]
    public List<Episode> Episodes { get; set; } = [];

    [JsonPropertyName("ttl")]
    [JsonPropertyOrder(14)]
    public int? TimeToLiveSeconds { get; set; } = IndexPreviewHandoff.LifetimeSeconds;

    [JsonPropertyName("fileKey")]
    [JsonPropertyOrder(1000)]
    public string FileKey => nameof(IndexPreviewHandoffChunk);
}
