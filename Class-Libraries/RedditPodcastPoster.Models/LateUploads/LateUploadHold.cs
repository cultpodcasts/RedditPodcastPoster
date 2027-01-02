using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Episodes;

namespace RedditPodcastPoster.Models.LateUploads;

/// <summary>
/// An upload that may be a late publication of a stored episode and waits for a person (#2308): add it as a new
/// episode, enrich one of the candidates with it, or do not add it. Nothing here is on the site or posted, because the
/// upload is not in the Episodes container until someone decides. Stored in the <c>LateUploadHolds</c> container.
/// <para>
/// <see cref="CosmosSelector.Id"/> is the id the upload takes if it is added, so applying "new episode" twice writes
/// one episode.
/// </para>
/// <para>
/// A hold that nobody has decided never expires. A "do not add" decision never expires either, so the indexer can keep
/// leaving that upload out. Other decisions expire after <see cref="DecidedTimeToLiveSeconds"/>: the episode in the
/// catalogue records them.
/// </para>
/// </summary>
[CosmosSelector(ModelType.LateUploadHold)]
public sealed class LateUploadHold : CosmosSelector, IFileKeyed
{
    public const int DecidedTimeToLiveSeconds = 30 * 24 * 60 * 60;

    public LateUploadHold()
    {
        ModelType = ModelType.LateUploadHold;
    }

    [JsonPropertyName("podcastId")]
    [JsonPropertyOrder(10)]
    public Guid PodcastId { get; set; }

    [JsonPropertyName("state")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    [JsonPropertyOrder(11)]
    public LateUploadHoldState State { get; set; } = LateUploadHoldState.Open;

    /// <summary>The episode as it would have been added.</summary>
    [JsonPropertyName("upload")]
    [JsonPropertyOrder(12)]
    public Episode Upload { get; set; } = new();

    /// <summary>The stored episodes a clue points at, as they were when the upload was held.</summary>
    [JsonPropertyName("candidates")]
    [JsonPropertyOrder(13)]
    public List<LateUploadCandidate> Candidates { get; set; } = [];

    /// <summary>A supervised curator's choice, waiting for a supervisor.</summary>
    [JsonPropertyName("proposal")]
    [JsonPropertyOrder(14)]
    public LateUploadProposal? Proposal { get; set; }

    /// <summary>The choice being applied, or applied.</summary>
    [JsonPropertyName("decision")]
    [JsonPropertyOrder(15)]
    public LateUploadDecision? Decision { get; set; }

    [JsonPropertyName("createdUtc")]
    [JsonPropertyOrder(16)]
    public DateTime CreatedUtc { get; set; }

    /// <summary>Cosmos per-item TTL (seconds from the last write); omitted while the item must not expire.</summary>
    [JsonPropertyName("ttl")]
    [JsonPropertyOrder(17)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TimeToLiveSeconds { get; set; }

    /// <summary>Cosmos ETag; read-only system property used for optimistic concurrency.</summary>
    [JsonPropertyName("_etag")]
    public string? ETag { get; set; }

    [JsonPropertyName("fileKey")]
    [JsonPropertyOrder(1000)]
    public string FileKey => nameof(LateUploadHold);

    public static int? TimeToLiveFor(LateUploadHold hold) =>
        hold.State == LateUploadHoldState.Decided && hold.Decision?.Choice != LateUploadChoice.DoNotAdd
            ? DecidedTimeToLiveSeconds
            : null;
}

public enum LateUploadHoldState
{
    /// <summary>Nobody has chosen.</summary>
    Open = 0,

    /// <summary>A supervised curator has chosen; a supervisor has not.</summary>
    AwaitingApproval,

    /// <summary>A choice is being applied to the catalogue. Only that same choice may be sent again.</summary>
    Applying,

    /// <summary>Terminal.</summary>
    Decided
}

public enum LateUploadChoice
{
    /// <summary>The upload is a stored episode: enrich it.</summary>
    SameEpisode = 0,

    /// <summary>Add the upload as a new episode.</summary>
    NewEpisode,

    /// <summary>Leave the upload out of the catalogue.</summary>
    DoNotAdd
}

public sealed class LateUploadCandidate
{
    [JsonPropertyName("episodeId")]
    public Guid EpisodeId { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("release")]
    public DateTime Release { get; set; }

    [JsonPropertyName("duration")]
    public TimeSpan Length { get; set; }

    /// <summary>The names of the agreeing clues: <c>Length</c>, <c>Number</c>, <c>Title</c>, <c>Opening</c>.</summary>
    [JsonPropertyName("clues")]
    public List<string> Clues { get; set; } = [];
}

public sealed class LateUploadProposal
{
    [JsonPropertyName("choice")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public LateUploadChoice Choice { get; set; }

    /// <summary>Set only for <see cref="LateUploadChoice.SameEpisode"/>.</summary>
    [JsonPropertyName("episodeId")]
    public Guid? EpisodeId { get; set; }

    [JsonPropertyName("submitterSubject")]
    public string SubmitterSubject { get; set; } = string.Empty;

    /// <summary>The submitter's supervisors; empty or absent when any supervisor may approve.</summary>
    [JsonPropertyName("supervisorSubjects")]
    public string[]? SupervisorSubjects { get; set; }

    [JsonPropertyName("proposedUtc")]
    public DateTime ProposedUtc { get; set; }
}

public sealed class LateUploadDecision
{
    [JsonPropertyName("choice")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public LateUploadChoice Choice { get; set; }

    [JsonPropertyName("episodeId")]
    public Guid? EpisodeId { get; set; }

    [JsonPropertyName("decidedBy")]
    public string DecidedBy { get; set; } = string.Empty;

    [JsonPropertyName("decidedUtc")]
    public DateTime DecidedUtc { get; set; }
}
