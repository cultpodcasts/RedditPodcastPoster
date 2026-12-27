using System.Buffers.Binary;
using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Cosmos;

namespace RedditPodcastPoster.Models.Catalogue;

/// <summary>
/// Header document in the dedicated <c>IndexPreviewHandoffs</c> Cosmos container for a podcast backlog-index preview
/// hand-off (cultpodcasts/RedditPodcastPoster#1656 / #1655). The preview (<c>GET podcast/index/{name}/backlog/preview</c>)
/// walks the whole catalogue and finds exactly the episodes a backlog index would add (plus cross-platform merge
/// candidates). It keeps them here, per podcast, so the confirm (<c>POST .../backlog</c>) indexes that set without
/// walking the catalogue a second time (the second walk is slower than the 150s on-demand budget on a large catalogue).
/// <para>
/// <b>Freshness contract:</b> the hand-off is a snapshot taken when the preview ran. Episodes published after the
/// preview are intentionally not part of the confirm run; the next hourly indexer run finds them. The hand-off expires
/// <see cref="LifetimeSeconds"/> (10 minutes) after it was written (<see cref="ExpiresUtc"/>); when confirming a
/// preview after expiry, the API returns an explicit preview-expired outcome so the curator can count again instead of
/// running a slow full catalogue walk.
/// </para>
/// <para>
/// The episodes live in <see cref="IndexPreviewHandoffChunk"/> documents in the same <c>IndexPreviewHandoffs</c>
/// container (a catalogue can hold more than one Cosmos document allows); this header is written last, so a header that
/// exists describes a complete set of chunks. Its id is <see cref="IdFor"/> of the podcast id (xor with
/// <see cref="IdNamespace"/>), distinct from every <see cref="ChunkIdFor"/>. Both documents carry a Cosmos <c>ttl</c>
/// (<c>IndexPreviewHandoffs</c> has container TTL enabled with <c>defaultTtl: -1</c>) and deliberately do not implement
/// <see cref="IFileKeyed"/> (ephemeral operational state).
/// </para>
/// </summary>
[CosmosSelector(ModelType.IndexPreviewHandoff)]
public sealed class IndexPreviewHandoff : CosmosSelector
{
    /// <summary>Namespace xor'd with the podcast id to form this document's Cosmos id.</summary>
    public static readonly Guid IdNamespace = Guid.Parse("5d0c7a3e-2f14-4b8e-a6c9-71e3b0d49f25");

    /// <summary>
    /// How long a preview's episodes stay available to the confirm (10 minutes / 600 s). Long enough for a curator to
    /// read the count and confirm; short enough that the snapshot is not mistaken for the catalogue's current state.
    /// </summary>
    public const int LifetimeSeconds = 10 * 60;

    public IndexPreviewHandoff()
    {
        ModelType = ModelType.IndexPreviewHandoff;
    }

    public static Guid IdFor(Guid podcastId) => Xor(podcastId, IdNamespace);

    /// <summary>Id of chunk <paramref name="index"/> of the hand-off for <paramref name="podcastId"/>.</summary>
    public static Guid ChunkIdFor(Guid podcastId, int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfEqual(index, int.MaxValue);

        var bytes = IdFor(podcastId).ToByteArray();
        Span<byte> indexBytes = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(indexBytes, index + 1);
        for (var i = 0; i < indexBytes.Length; i++)
        {
            bytes[bytes.Length - 1 - i] ^= indexBytes[i];
        }

        return new Guid(bytes);
    }

    private static Guid Xor(Guid value, Guid mask)
    {
        var valueBytes = value.ToByteArray();
        var maskBytes = mask.ToByteArray();
        for (var i = 0; i < valueBytes.Length; i++)
        {
            valueBytes[i] ^= maskBytes[i];
        }

        return new Guid(valueBytes);
    }

    /// <summary>The podcast this hand-off belongs to — not the Cosmos document id.</summary>
    [JsonPropertyName("podcastId")]
    [JsonPropertyOrder(10)]
    public Guid PodcastId { get; set; }

    /// <summary>Identifies the preview that wrote this hand-off; its chunks carry the same value.</summary>
    [JsonPropertyName("attemptId")]
    [JsonPropertyOrder(11)]
    public Guid AttemptId { get; set; }

    [JsonPropertyName("createdUtc")]
    [JsonPropertyOrder(12)]
    public DateTime CreatedUtc { get; set; }

    [JsonPropertyName("expiresUtc")]
    [JsonPropertyOrder(13)]
    public DateTime ExpiresUtc { get; set; }

    /// <summary>Episodes the preview counted as new (what the curator was told).</summary>
    [JsonPropertyName("newEpisodeCount")]
    [JsonPropertyOrder(14)]
    public int NewEpisodeCount { get; set; }

    /// <summary>The subset of <see cref="NewEpisodeCount"/> that would be saved as ignored.</summary>
    [JsonPropertyName("ignoredEpisodeCount")]
    [JsonPropertyOrder(15)]
    public int IgnoredEpisodeCount { get; set; }

    /// <summary>Episodes held across the chunks (newly added episodes plus any eliminated or cross-platform merged candidates).</summary>
    [JsonPropertyName("episodeCount")]
    [JsonPropertyOrder(16)]
    public int EpisodeCount { get; set; }

    [JsonPropertyName("chunkCount")]
    [JsonPropertyOrder(17)]
    public int ChunkCount { get; set; }

    [JsonPropertyName("ttl")]
    [JsonPropertyOrder(18)]
    public int? TimeToLiveSeconds { get; set; } = LifetimeSeconds;
}
