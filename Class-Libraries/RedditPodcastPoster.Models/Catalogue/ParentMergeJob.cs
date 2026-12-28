using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Cosmos;

namespace RedditPodcastPoster.Models.Catalogue;

/// <summary>
/// One merge of a source parent into a target (#1921, <c>docs/merge-podcasts-command-design.md</c>), in the
/// <c>ParentMergeJobs</c> container. Id is the merge id. Short-lived status: it expires a week after its last write,
/// while the <see cref="ParentMergeBackup"/> rows that undo needs are kept for longer.
/// </summary>
[CosmosSelector(ModelType.ParentMergeJob)]
public sealed class ParentMergeJob : CosmosSelector, IFileKeyed
{
    public const int DefaultTimeToLiveSeconds = 7 * 24 * 60 * 60;

    public ParentMergeJob()
    {
        ModelType = ModelType.ParentMergeJob;
    }

    [JsonPropertyName("targetId")]
    [JsonPropertyOrder(10)]
    public Guid TargetId { get; set; }

    [JsonPropertyName("sourceId")]
    [JsonPropertyOrder(11)]
    public Guid SourceId { get; set; }

    [JsonPropertyName("phase")]
    [JsonPropertyOrder(12)]
    public ParentMergeJobPhase Phase { get; set; }

    [JsonPropertyName("enqueuedUtc")]
    [JsonPropertyOrder(13)]
    public DateTime EnqueuedUtc { get; set; }

    [JsonPropertyName("startedUtc")]
    [JsonPropertyOrder(14)]
    public DateTime? StartedUtc { get; set; }

    [JsonPropertyName("completedUtc")]
    [JsonPropertyOrder(15)]
    public DateTime? CompletedUtc { get; set; }

    [JsonPropertyName("moved")]
    [JsonPropertyOrder(16)]
    public int Moved { get; set; }

    [JsonPropertyName("merged")]
    [JsonPropertyOrder(17)]
    public int Merged { get; set; }

    [JsonPropertyName("leftBehind")]
    [JsonPropertyOrder(18)]
    public int LeftBehind { get; set; }

    [JsonPropertyName("failureReason")]
    [JsonPropertyOrder(19)]
    public string? FailureReason { get; set; }

    /// <summary>
    /// How many rows were saved and read back; set before the first write. Null means nothing has been written to
    /// either parent yet, so a restart plans afresh.
    /// </summary>
    [JsonPropertyName("backedUpRows")]
    [JsonPropertyOrder(21)]
    public int? BackedUpRows { get; set; }

    /// <summary>How many episodes the undo put back (#2181).</summary>
    [JsonPropertyName("restored")]
    [JsonPropertyOrder(22)]
    public int Restored { get; set; }

    /// <summary>What the undo left alone, and why.</summary>
    [JsonPropertyName("skipped")]
    [JsonPropertyOrder(23)]
    public List<ParentMergeSkipped> Skipped { get; set; } = [];

    /// <summary>Cosmos per-item TTL (seconds from the last write). Must serialise as <c>ttl</c>.</summary>
    [JsonPropertyName("ttl")]
    [JsonPropertyOrder(20)]
    public int? TimeToLiveSeconds { get; set; } = DefaultTimeToLiveSeconds;

    [JsonPropertyName("fileKey")]
    [JsonPropertyOrder(1000)]
    public string FileKey => nameof(ParentMergeJob);
}

/// <summary>An item an undo did not restore: the episode on the source, or the source podcast itself.</summary>
public sealed class ParentMergeSkipped
{
    [JsonPropertyName("id")]
    public Guid Id { get; set; }

    [JsonPropertyName("reason")]
    public string Reason { get; set; } = string.Empty;
}

public enum ParentMergeJobPhase
{
    Queued = 0,
    Running = 1,
    Completed = 2,
    Failed = 3,
    Incomplete = 4,
    Undoing = 5,
    Undone = 6
}
