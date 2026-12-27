using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Cosmos;

namespace RedditPodcastPoster.Models.Catalogue;

/// <summary>
/// Durable record of the latest podcast backlog-confirm job (#1668), stored in the dedicated
/// <c>BacklogConfirmJobs</c> Cosmos container (not LookUps). One document per podcast: its id is a deterministic Guid
/// derived from the podcast id (xor with a fixed namespace), which is also the <c>jobId</c> the API returns, so a
/// podcast has at most one live job (single-flight) and the latest job replaces the last one.
/// <para>
/// A cold-start backlog confirm can add hundreds of episodes, and enriching them all inside one HTTP request loses
/// everything to the ~100 s proxy timeout or the 150 s on-demand budget. The job instead works through the preview's
/// episodes in batches and persists <see cref="ProcessedEpisodes"/> after every batch: each batch is enriched and
/// saved by its own on-demand index run (idempotent by episode id: the merge matches what is stored), so a crash,
/// a budget cut or a retry resumes at the next batch and never leaves a saved episode unenriched.
/// </para>
/// <para>
/// Like <see cref="ParentKindTransferJob"/> it is a short-lived status record, not a durable lookup: it expires on its
/// own <see cref="TimeToLiveSeconds"/> after its last write (the container has TTL enabled with defaultTtl -1, so only
/// documents that set <c>ttl</c> expire). Every reader must treat an absent job as "no job".
/// </para>
/// </summary>
[CosmosSelector(ModelType.BacklogConfirmJob)]
public sealed class BacklogConfirmJob : CosmosSelector, IFileKeyed
{
    /// <summary>Namespace xor'd with the podcast id to form this document's Cosmos id (and the job id).</summary>
    public static readonly Guid IdNamespace = Guid.Parse("e4a7d2c1-8b36-4f09-b5d1-3a9c6e7f2048");

    /// <summary>A finished job stays queryable for a week; each progress write restarts the clock.</summary>
    public const int DefaultTimeToLiveSeconds = 7 * 24 * 60 * 60;

    public BacklogConfirmJob()
    {
        ModelType = ModelType.BacklogConfirmJob;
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

    [JsonPropertyName("podcastName")]
    [JsonPropertyOrder(11)]
    public string? PodcastName { get; set; }

    /// <summary>True when the confirm was a confirm of a preview (the hand-off was required when it was accepted).</summary>
    [JsonPropertyName("requirePreview")]
    [JsonPropertyOrder(12)]
    public bool RequirePreview { get; set; }

    [JsonPropertyName("phase")]
    [JsonPropertyOrder(13)]
    public BacklogConfirmJobPhase Phase { get; set; }

    [JsonPropertyName("enqueuedUtc")]
    [JsonPropertyOrder(14)]
    public DateTime EnqueuedUtc { get; set; }

    [JsonPropertyName("startedUtc")]
    [JsonPropertyOrder(15)]
    public DateTime? StartedUtc { get; set; }

    /// <summary>
    /// Heartbeat: last time the worker wrote progress. A Running job whose heartbeat is older than the stale window
    /// belongs to a worker that died and may be resumed or re-enqueued.
    /// </summary>
    [JsonPropertyName("lastProgressUtc")]
    [JsonPropertyOrder(16)]
    public DateTime? LastProgressUtc { get; set; }

    [JsonPropertyName("completedUtc")]
    [JsonPropertyOrder(17)]
    public DateTime? CompletedUtc { get; set; }

    /// <summary>Identifies the worker invocation that owns a Running job (a duplicate delivery does not take it over while fresh).</summary>
    [JsonPropertyName("workerId")]
    [JsonPropertyOrder(18)]
    public Guid? WorkerId { get; set; }

    /// <summary>The preview hand-off attempt the job works through; a resume continues only the same attempt.</summary>
    [JsonPropertyName("previewAttemptId")]
    [JsonPropertyOrder(19)]
    public Guid? PreviewAttemptId { get; set; }

    /// <summary>Episodes the job has to process (the preview's set); 0 until the worker has taken the hand-off.</summary>
    [JsonPropertyName("totalEpisodes")]
    [JsonPropertyOrder(20)]
    public int TotalEpisodes { get; set; }

    /// <summary>
    /// Leading episodes of the (deterministically ordered) set already enriched and saved: the resume point. Only ever
    /// advances after a batch is persisted.
    /// </summary>
    [JsonPropertyName("processedEpisodes")]
    [JsonPropertyOrder(21)]
    public int ProcessedEpisodes { get; set; }

    /// <summary>Episodes the batches reported as saved (new or enriched), for the curator's summary.</summary>
    [JsonPropertyName("savedEpisodes")]
    [JsonPropertyOrder(22)]
    public int SavedEpisodes { get; set; }

    /// <summary>Current batch size; halved when a batch is cut by the on-demand budget.</summary>
    [JsonPropertyName("batchSize")]
    [JsonPropertyOrder(23)]
    public int BatchSize { get; set; }

    /// <summary>Consecutive batch failures; the job fails (resumable by a retry) when this reaches the limit.</summary>
    [JsonPropertyName("consecutiveBatchFailures")]
    [JsonPropertyOrder(24)]
    public int ConsecutiveBatchFailures { get; set; }

    [JsonPropertyName("failureReason")]
    [JsonPropertyOrder(25)]
    public string? FailureReason { get; set; }

    /// <summary>Cosmos per-item TTL (seconds from the last write). Must serialise as <c>ttl</c>, the only name Cosmos honours.</summary>
    [JsonPropertyName("ttl")]
    [JsonPropertyOrder(26)]
    public int? TimeToLiveSeconds { get; set; } = DefaultTimeToLiveSeconds;

    [JsonPropertyName("fileKey")]
    [JsonPropertyOrder(1000)]
    public string FileKey => nameof(BacklogConfirmJob);
}

public enum BacklogConfirmJobPhase
{
    Queued = 0,
    Running = 1,
    Completed = 2,
    Failed = 3
}
