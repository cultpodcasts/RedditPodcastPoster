using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Cosmos;

namespace RedditPodcastPoster.Models.Catalogue;

/// <summary>
/// Record of the latest podcast kind-transfer job for a source podcast, stored in the dedicated
/// <c>ParentKindTransferJobs</c> Cosmos container (not LookUps). Id is a deterministic Guid derived from the podcast
/// id (xor with a fixed namespace), distinct from the single-flight <see cref="ParentKindTransferLock"/> marker,
/// which uses the podcast id itself and stays in LookUps.
/// <para>
/// The job is a short-lived, curator-facing status record, not a durable lookup. It expires on its own
/// <see cref="TimeToLiveSeconds"/> after its last write (the container has TTL enabled with defaultTtl -1, so
/// only documents that set <c>ttl</c> expire). Every reader must therefore treat an absent job as "no job": the
/// transfer status is then derived from the podcast and the same-id TV show / news organisation. Jobs written to
/// LookUps before the dedicated container existed are orphaned and never read.
/// </para>
/// </summary>
[CosmosSelector(ModelType.ParentKindTransferJob)]
public sealed class ParentKindTransferJob : CosmosSelector, IFileKeyed
{
    /// <summary>Namespace xor'd with the podcast id to form this document's Cosmos id.</summary>
    public static readonly Guid IdNamespace = Guid.Parse("b3e1c9a0-4f62-4d8e-9a17-6c2d8f0e5b41");

    /// <summary>
    /// A finished transfer stays queryable for a week (as <see cref="Films.FilmTrailerClaim.DefaultTimeToLiveSeconds"/>);
    /// each phase write restarts the clock, so a live job never expires mid-transfer.
    /// </summary>
    public const int DefaultTimeToLiveSeconds = 7 * 24 * 60 * 60;

    public ParentKindTransferJob()
    {
        ModelType = ModelType.ParentKindTransferJob;
    }

    public static Guid IdFor(Guid podcastId)
    {
        var podcastBytes = podcastId.ToByteArray();
        var namespaceBytes = IdNamespace.ToByteArray();
        for (var i = 0; i < podcastBytes.Length; i++)
        {
            podcastBytes[i] ^= namespaceBytes[i];
        }

        return new Guid(podcastBytes);
    }

    [JsonPropertyName("podcastId")]
    [JsonPropertyOrder(10)]
    public Guid PodcastId { get; set; }

    [JsonPropertyName("targetKind")]
    [JsonPropertyOrder(11)]
    public CatalogueParentKind TargetKind { get; set; }

    [JsonPropertyName("phase")]
    [JsonPropertyOrder(12)]
    public ParentKindTransferJobPhase Phase { get; set; }

    [JsonPropertyName("enqueuedUtc")]
    [JsonPropertyOrder(13)]
    public DateTime EnqueuedUtc { get; set; }

    [JsonPropertyName("startedUtc")]
    [JsonPropertyOrder(14)]
    public DateTime? StartedUtc { get; set; }

    [JsonPropertyName("completedUtc")]
    [JsonPropertyOrder(15)]
    public DateTime? CompletedUtc { get; set; }

    [JsonPropertyName("playableCount")]
    [JsonPropertyOrder(16)]
    public int PlayableCount { get; set; }

    [JsonPropertyName("failureIndexingPlayables")]
    [JsonPropertyOrder(17)]
    public bool FailureIndexingPlayables { get; set; }

    [JsonPropertyName("failureReason")]
    [JsonPropertyOrder(18)]
    public string? FailureReason { get; set; }

    /// <summary>
    /// Cosmos per-item TTL (seconds from the last write). Must serialise as <c>ttl</c>, the only name Cosmos honours.
    /// </summary>
    [JsonPropertyName("ttl")]
    [JsonPropertyOrder(19)]
    public int? TimeToLiveSeconds { get; set; } = DefaultTimeToLiveSeconds;

    /// <summary>
    /// When a move to NewsPodcast read its copy back and compared it (ADR 0008). Until then the source row is the one
    /// every read returns, after it the destination row.
    /// </summary>
    [JsonPropertyName("copyVerifiedUtc")]
    [JsonPropertyOrder(20)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? CopyVerifiedUtc { get; set; }

    [JsonPropertyName("fileKey")]
    [JsonPropertyOrder(1000)]
    public string FileKey => nameof(ParentKindTransferJob);
}

public enum ParentKindTransferJobPhase
{
    Queued = 0,
    Running = 1,
    Completed = 2,
    Failed = 3,
    Incomplete = 4
}
