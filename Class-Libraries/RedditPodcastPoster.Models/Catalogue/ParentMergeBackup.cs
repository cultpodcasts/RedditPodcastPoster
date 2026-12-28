using System.Text.Json;
using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Cosmos;

namespace RedditPodcastPoster.Models.Catalogue;

/// <summary>
/// The stored document of one row as it was before a merge touched it (#1921), in the <c>ParentMergeBackups</c>
/// container: partition <see cref="MergeId"/>, id the row's own id. Kept 90 days (Jon, 27 Dec 2026). The document is
/// written once; afterwards only <see cref="Outcome"/> is added, saying what the merge did, so undo can put back
/// that and nothing else.
/// </summary>
[CosmosSelector(ModelType.ParentMergeBackup)]
public sealed class ParentMergeBackup : CosmosSelector, IFileKeyed
{
    public const int DefaultTimeToLiveSeconds = 90 * 24 * 60 * 60;

    public ParentMergeBackup()
    {
        ModelType = ModelType.ParentMergeBackup;
    }

    [JsonPropertyName("mergeId")]
    [JsonPropertyOrder(10)]
    public Guid MergeId { get; set; }

    [JsonPropertyName("targetId")]
    [JsonPropertyOrder(11)]
    public Guid TargetId { get; set; }

    [JsonPropertyName("sourceId")]
    [JsonPropertyOrder(12)]
    public Guid SourceId { get; set; }

    [JsonPropertyName("kind")]
    [JsonPropertyOrder(13)]
    public ParentMergeBackupKind Kind { get; set; }

    /// <summary>The parent that held the row: the source or the target.</summary>
    [JsonPropertyName("ownerId")]
    [JsonPropertyOrder(14)]
    public Guid OwnerId { get; set; }

    [JsonPropertyName("document")]
    [JsonPropertyOrder(15)]
    public JsonElement? Document { get; set; }

    [JsonPropertyName("outcome")]
    [JsonPropertyOrder(16)]
    public ParentMergeOutcome? Outcome { get; set; }

    /// <summary>
    /// What the merge planned to do with an episode, written with the row before anything changes, so a restarted job
    /// follows the same plan instead of planning again against half-merged rows. Null on a parent row and on a target
    /// episode that is only merged into.
    /// </summary>
    [JsonPropertyName("plannedAction")]
    [JsonPropertyOrder(17)]
    public ParentMergeAction? PlannedAction { get; set; }

    /// <summary>The target episode a planned merge goes into.</summary>
    [JsonPropertyName("plannedTargetItemId")]
    [JsonPropertyOrder(18)]
    public Guid? PlannedTargetItemId { get; set; }

    [JsonPropertyName("ttl")]
    [JsonPropertyOrder(19)]
    public int? TimeToLiveSeconds { get; set; } = DefaultTimeToLiveSeconds;

    [JsonPropertyName("fileKey")]
    [JsonPropertyOrder(1000)]
    public string FileKey => nameof(ParentMergeBackup);
}

public enum ParentMergeBackupKind
{
    Podcast = 0,
    Episode = 1,

    /// <summary>
    /// The target's own copy of an episode being moved, left by a stopped merge. Its row id is derived, because the
    /// source row has the episode's id; the saved document carries the episode id.
    /// </summary>
    TargetCopy = 2
}

public enum ParentMergeAction
{
    Moved = 0,
    Merged = 1,
    Removed = 2
}

/// <summary>What the merge did to a backed-up row.</summary>
public sealed class ParentMergeOutcome
{
    [JsonPropertyName("action")]
    public ParentMergeAction Action { get; set; }

    /// <summary>The episode a merged row went into, or the parent a removed source was merged into.</summary>
    [JsonPropertyName("targetItemId")]
    public Guid? TargetItemId { get; set; }

    [JsonPropertyName("addedServices")]
    public List<string> AddedServices { get; set; } = [];

    [JsonPropertyName("addedSubjects")]
    public List<string> AddedSubjects { get; set; } = [];

    /// <summary>YouTube video ids of the extra uploads the merge added to the target episode.</summary>
    [JsonPropertyName("addedAlternates")]
    public List<string> AddedAlternates { get; set; } = [];

    [JsonPropertyName("addedGuests")]
    public List<string> AddedGuests { get; set; } = [];

    /// <summary>The row's version after the merge wrote it; undo leaves a row alone when it has moved on.</summary>
    [JsonPropertyName("etagAfter")]
    public string? ETagAfter { get; set; }

    /// <summary>An undo put this row back (#2181), so a re-run leaves it alone.</summary>
    [JsonPropertyName("undone")]
    public bool Undone { get; set; }
}
