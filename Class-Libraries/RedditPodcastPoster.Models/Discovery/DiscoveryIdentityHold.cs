using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Cosmos;

namespace RedditPodcastPoster.Models.Discovery;

/// <summary>
/// A discovered YouTube video that several podcasts could own and the curator has to place (#1703). It is recorded
/// instead of failing the discovery ingest with an ambiguous-podcast error: the channel is shared by several
/// playlist-scoped podcasts and none of their playlists contain the video.
/// <para>
/// One document per discovery result: the Cosmos id is the discovery result id, so recording the same ambiguity again
/// (a retry, a re-run of the same report) updates the hold instead of adding a second one, and a hold that is already
/// <see cref="DiscoveryIdentityHoldState.Resolved"/> or <see cref="DiscoveryIdentityHoldState.Dismissed"/> is never
/// reopened. Stored in the dedicated <c>DiscoveryIdentityHolds</c> container (not LookUps).
/// </para>
/// <para>
/// Operational curator state, not a durable lookup: it expires on its own <see cref="TimeToLiveSeconds"/> (the
/// container has TTL enabled with defaultTtl -1, so only documents that set <c>ttl</c> expire). An Open hold lives
/// 30 days from its last write; a finished one 7 days. The store sets <c>ttl</c> from the state on every write.
/// </para>
/// </summary>
[CosmosSelector(ModelType.DiscoveryIdentityHold)]
public sealed class DiscoveryIdentityHold : CosmosSelector, IFileKeyed
{
    /// <summary>An open hold waits a month for a curator; each write restarts the clock.</summary>
    public const int OpenTimeToLiveSeconds = 30 * 24 * 60 * 60;

    /// <summary>A resolved or dismissed hold stays queryable for a week (idempotent replays, UI reconcile).</summary>
    public const int FinishedTimeToLiveSeconds = 7 * 24 * 60 * 60;

    public DiscoveryIdentityHold()
    {
        ModelType = ModelType.DiscoveryIdentityHold;
    }

    /// <summary>The discovery result this hold is for (the document id). Never changes.</summary>
    [JsonIgnore]
    public Guid DiscoveryResultId => Id;

    /// <summary>The discovery report that holds the result; the resolve re-submits the result from it.</summary>
    [JsonPropertyName("discoveryResultsDocumentId")]
    [JsonPropertyOrder(10)]
    public Guid DiscoveryResultsDocumentId { get; set; }

    [JsonPropertyName("state")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    [JsonPropertyOrder(11)]
    public DiscoveryIdentityHoldState State { get; set; } = DiscoveryIdentityHoldState.Open;

    /// <summary>The podcasts that share the channel; the curator's choice is one of these.</summary>
    [JsonPropertyName("candidates")]
    [JsonPropertyOrder(12)]
    public List<DiscoveryIdentityHoldCandidate> Candidates { get; set; } = [];

    /// <summary>The candidate the UI selects by default, set only when the result makes exactly one obvious.</summary>
    [JsonPropertyName("preselectedPodcastId")]
    [JsonPropertyOrder(13)]
    public Guid? PreselectedPodcastId { get; set; }

    [JsonPropertyName("videoId")]
    [JsonPropertyOrder(14)]
    public string? VideoId { get; set; }

    [JsonPropertyName("videoUrl")]
    [JsonPropertyOrder(15)]
    public Uri? VideoUrl { get; set; }

    [JsonPropertyName("title")]
    [JsonPropertyOrder(16)]
    public string? Title { get; set; }

    [JsonPropertyName("thumbnailUrl")]
    [JsonPropertyOrder(17)]
    public Uri? ThumbnailUrl { get; set; }

    [JsonPropertyName("channelId")]
    [JsonPropertyOrder(18)]
    public string? ChannelId { get; set; }

    [JsonPropertyName("channelTitle")]
    [JsonPropertyOrder(19)]
    public string? ChannelTitle { get; set; }

    [JsonPropertyName("createdUtc")]
    [JsonPropertyOrder(20)]
    public DateTime CreatedUtc { get; set; }

    /// <summary>When the hold was resolved or dismissed.</summary>
    [JsonPropertyName("closedUtc")]
    [JsonPropertyOrder(21)]
    public DateTime? ClosedUtc { get; set; }

    /// <summary>The podcast the curator chose, once <see cref="DiscoveryIdentityHoldState.Resolved"/>.</summary>
    [JsonPropertyName("resolvedPodcastId")]
    [JsonPropertyOrder(22)]
    public Guid? ResolvedPodcastId { get; set; }

    /// <summary>Cosmos per-item TTL (seconds from the last write). Must serialise as <c>ttl</c>, the only name Cosmos honours.</summary>
    [JsonPropertyName("ttl")]
    [JsonPropertyOrder(23)]
    public int? TimeToLiveSeconds { get; set; } = OpenTimeToLiveSeconds;

    [JsonPropertyName("fileKey")]
    [JsonPropertyOrder(1000)]
    public string FileKey => nameof(DiscoveryIdentityHold);

    public static int TimeToLiveFor(DiscoveryIdentityHoldState state) =>
        state == DiscoveryIdentityHoldState.Open ? OpenTimeToLiveSeconds : FinishedTimeToLiveSeconds;
}

public sealed class DiscoveryIdentityHoldCandidate
{
    [JsonPropertyName("podcastId")]
    public Guid PodcastId { get; set; }

    /// <summary>The podcast's name when the hold was recorded (the UI shows it in the picker).</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }
}

public enum DiscoveryIdentityHoldState
{
    Open = 0,
    Resolved = 1,
    Dismissed = 2
}
