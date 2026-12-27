using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Cosmos;

namespace RedditPodcastPoster.Models.Catalogue;

/// <summary>
/// LookUps marker that a podcast is part of a merge (#1921), one for the source and one for the target. Its id is
/// <see cref="IdFor"/> of the podcast id, so it never collides with the kind-transfer marker, which uses the podcast id
/// itself. A marker whose last heartbeat is older than the stale window belongs to a merge that died.
/// </summary>
[CosmosSelector(ModelType.ParentMergeLock)]
public sealed class ParentMergeLock : CosmosSelector, IFileKeyed
{
    /// <summary>Namespace xor'd with the podcast id to form this document's Cosmos id.</summary>
    public static readonly Guid IdNamespace = Guid.Parse("5d2b7c19-84ae-4f6b-b3d1-0c6a9e2f41a8");

    public ParentMergeLock()
    {
        ModelType = ModelType.ParentMergeLock;
    }

    public static Guid IdFor(Guid parentId)
    {
        var parentBytes = parentId.ToByteArray();
        var namespaceBytes = IdNamespace.ToByteArray();
        for (var i = 0; i < parentBytes.Length; i++)
        {
            parentBytes[i] ^= namespaceBytes[i];
        }

        return new Guid(parentBytes);
    }

    [JsonPropertyName("parentId")]
    [JsonPropertyOrder(10)]
    public Guid ParentId { get; set; }

    [JsonPropertyName("mergeId")]
    [JsonPropertyOrder(11)]
    public Guid MergeId { get; set; }

    [JsonPropertyName("heartbeatUtc")]
    [JsonPropertyOrder(12)]
    public DateTime HeartbeatUtc { get; set; }

    /// <summary>Changes each time the marker is taken, so an earlier holder can tell it lost it.</summary>
    [JsonPropertyName("attemptId")]
    [JsonPropertyOrder(13)]
    public Guid AttemptId { get; set; }

    /// <summary>Cosmos per-item TTL (seconds from the last write).</summary>
    [JsonPropertyName("ttl")]
    [JsonPropertyOrder(14)]
    public int? TimeToLiveSeconds { get; set; }

    [JsonPropertyName("fileKey")]
    [JsonPropertyOrder(1000)]
    public string FileKey => nameof(ParentMergeLock);
}
