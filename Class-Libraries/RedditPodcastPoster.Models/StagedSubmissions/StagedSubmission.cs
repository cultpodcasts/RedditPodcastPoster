using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.Cosmos;

namespace RedditPodcastPoster.Models.StagedSubmissions;

/// <summary>
/// A submit held in the dedicated <c>StagedSubmissions</c> Cosmos container until a curator confirms Add
/// (cultpodcasts/RedditPodcastPoster#1211, option A). Nothing is written to the catalogue while an item is staged:
/// it carries the scraped item, the best-guess kind, the proposed parent and, for a platform link with an
/// unrecognised owner, the server-derived owner ids, so the Add dialog can confirm or change the kind and parent.
/// <para>
/// Lifecycle: <see cref="StagedSubmissionState.Staged"/> → (<see cref="StagedSubmissionState.AwaitingSupervisorReview"/>)
/// → <see cref="StagedSubmissionState.Committing"/> → <see cref="StagedSubmissionState.Committed"/>, or
/// → <see cref="StagedSubmissionState.Discarded"/>. Expiry is Cosmos per-item <c>ttl</c> (see
/// <see cref="StagedSubmissionTtl"/>); the repository recomputes <see cref="TimeToLiveSeconds"/> and
/// <see cref="ExpiresAt"/> from <see cref="State"/> on every write. All date-times are UTC.
/// </para>
/// </summary>
[CosmosSelector(ModelType.StagedSubmission)]
public sealed class StagedSubmission : CosmosSelector
{
    public StagedSubmission()
    {
        ModelType = ModelType.StagedSubmission;
    }

    [JsonPropertyName("state")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    [JsonPropertyOrder(10)]
    public StagedSubmissionState State { get; set; } = StagedSubmissionState.Staged;

    [JsonPropertyName("source")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    [JsonPropertyOrder(20)]
    public StagedSubmissionSource Source { get; set; } = StagedSubmissionSource.Website;

    /// <summary>The URL exactly as submitted.</summary>
    [JsonPropertyName("submittedUrl")]
    [JsonPropertyOrder(30)]
    public required Uri SubmittedUrl { get; set; }

    /// <summary>
    /// Normalised forms of every URL the item covers (a discovery result can carry Spotify, Apple and YouTube URLs).
    /// Used to find an already-staged item for the same link.
    /// </summary>
    [JsonPropertyName("normalisedUrls")]
    [JsonPropertyOrder(40)]
    public string[] NormalisedUrls { get; set; } = [];

    /// <summary>Membership service key (e.g. <c>spotify</c>, <c>cbcGem</c>), when known.</summary>
    [JsonPropertyName("service")]
    [JsonPropertyOrder(50)]
    public string? Service { get; set; }

    [JsonPropertyName("submitter")]
    [JsonPropertyOrder(60)]
    public required StagedSubmissionSubmitter Submitter { get; set; }

    /// <summary>Discovery result this item was staged from. <c>null</c> unless <see cref="Source"/> is Discovery.</summary>
    [JsonPropertyName("discoveryResultId")]
    [JsonPropertyOrder(70)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? DiscoveryResultId { get; set; }

    [JsonPropertyName("createdAt")]
    [JsonPropertyOrder(80)]
    public DateTime CreatedAt { get; set; }

    [JsonPropertyName("updatedAt")]
    [JsonPropertyOrder(90)]
    public DateTime UpdatedAt { get; set; }

    /// <summary>When Cosmos will purge the item: <see cref="UpdatedAt"/> plus the state's ttl.</summary>
    [JsonPropertyName("expiresAt")]
    [JsonPropertyOrder(100)]
    public DateTime ExpiresAt { get; set; }

    [JsonPropertyName("scraped")]
    [JsonPropertyOrder(110)]
    public StagedSubmissionScrapedItem Scraped { get; set; } = new();

    [JsonPropertyName("guess")]
    [JsonPropertyOrder(120)]
    public StagedSubmissionGuess? Guess { get; set; }

    /// <summary>Server-derived owner of a platform link (R2). <c>null</c> when the URL has no platform owner.</summary>
    [JsonPropertyName("owner")]
    [JsonPropertyOrder(130)]
    public StagedSubmissionOwner? Owner { get; set; }

    /// <summary>Proposed parent for a parent-bearing kind. <c>null</c> for a film.</summary>
    [JsonPropertyName("proposedParent")]
    [JsonPropertyOrder(140)]
    public StagedSubmissionParent? ProposedParent { get; set; }

    /// <summary>
    /// The curator's decisions. Stored by a SupervisedCurator's Add (AwaitingSupervisorReview), read on approve;
    /// <c>null</c> until then. A non-supervised commit does not store it before the commit writes.
    /// </summary>
    [JsonPropertyName("decision")]
    [JsonPropertyOrder(145)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StagedSubmissionDecision? Decision { get; set; }

    /// <summary>
    /// Every supervisor return, oldest first (#1702). Kept after the item goes back to Staged, so the submitter and the
    /// supervisor can see why it came back. Empty until an item is returned.
    /// </summary>
    [JsonPropertyName("returns")]
    [JsonPropertyOrder(146)]
    public List<StagedSubmissionReturn> Returns { get; set; } = [];

    /// <summary>Written when Add is confirmed. <c>null</c> until then.</summary>
    [JsonPropertyName("commit")]
    [JsonPropertyOrder(150)]
    public StagedSubmissionCommit? Commit { get; set; }

    [JsonPropertyName("discardReason")]
    [JsonPropertyOrder(160)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DiscardReason { get; set; }

    /// <summary>Auth0 subject of whoever discarded the item (the submitter, or a curator for another submitter's item). Omitted until discarded (#1699).</summary>
    [JsonPropertyName("discardedBy")]
    [JsonPropertyOrder(161)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DiscardedBy { get; set; }

    /// <summary>
    /// True for a supervised submitter's Discovery pick staged directly (#2253): it has no supervised curator's Add to
    /// approve, so a supervisor the submitter has, or an admin, creates it with an ordinary commit. Omitted otherwise.
    /// </summary>
    [JsonPropertyName("supervisorCreates")]
    [JsonPropertyOrder(162)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? SupervisorCreates { get; set; }

    [JsonPropertyName("submitterNotes")]
    [JsonPropertyOrder(163)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StagedSubmitterNotes? SubmitterNotes { get; set; }

    /// <summary>The curator's choices for the episode, applied when it is created (#2253).</summary>
    [JsonPropertyName("choices")]
    [JsonPropertyOrder(164)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StagedSubmissionChoices? Choices { get; set; }

    /// <summary>
    /// Cosmos per-item TTL in seconds from the last write. Must serialise as <c>ttl</c>, the only name Cosmos honours.
    /// The container has <c>defaultTtl: -1</c>, so only items that set it expire.
    /// </summary>
    [JsonPropertyName("ttl")]
    [JsonPropertyOrder(170)]
    public int? TimeToLiveSeconds { get; set; } = StagedSubmissionTtl.PendingSeconds;

    /// <summary>Cosmos ETag; read-only system property used for optimistic concurrency.</summary>
    [JsonPropertyName("_etag")]
    public string? ETag { get; set; }
}

public enum StagedSubmissionState
{
    /// <summary>Waiting for a curator to Add, Discard or let it expire.</summary>
    Staged = 0,

    /// <summary>A SupervisedCurator pressed Add; waiting for a supervisor to approve or return it.</summary>
    AwaitingSupervisorReview,

    /// <summary>Add confirmed; catalogue writes in progress with pre-allocated ids (resumable).</summary>
    Committing,

    /// <summary>Terminal: the catalogue documents were written.</summary>
    Committed,

    /// <summary>Terminal: thrown away by a curator or the submitter, or found to exist already at commit.</summary>
    Discarded
}

public enum StagedSubmissionSource
{
    Website = 0,
    Discovery,

    /// <summary>Promoted by a curator from the signed-out D1 submissions queue (#2019).</summary>
    SignedOutQueue
}

public enum StagedSubmissionConfidence
{
    Low = 0,
    Medium,
    High
}

public enum StagedSubmissionParentMode
{
    Existing = 0,
    New,
    Ambiguous
}

/// <summary>
/// Parent a staged item can attach to or create. Includes <see cref="NewsShow"/> (#1616) as well as
/// podcast, TV show and news organisation, because a news-report submit can already attach to a news show
/// and a stored string enum cannot grow after staged documents exist.
/// </summary>
[JsonConverter(typeof(StagedSubmissionParentKindJsonConverter))]
public enum StagedSubmissionParentKind
{
    Podcast = 0,
    TvShow,
    NewsOrganisation,
    NewsShow
}

/// <summary>What holds a claimed owner when a staged commit's new parent is refused (#1861): a podcast, or another parent.</summary>
public enum StagedSubmissionClaimantKind
{
    Podcast = 0,
    TvShow,
    NewsOrganisation,
    NewsShow
}

/// <summary>String-name only converter for <see cref="StagedSubmissionParentKind"/> (integer JSON is rejected).</summary>
public sealed class StagedSubmissionParentKindJsonConverter()
    : JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false);

public sealed class StagedSubmissionSubmitter
{
    /// <summary>Auth0 subject of the caller.</summary>
    [JsonPropertyName("subject")]
    [JsonPropertyOrder(10)]
    public required string Subject { get; set; }

    /// <summary>The display name set for the caller when they submitted (#2214). <c>null</c> when none is set.</summary>
    [JsonPropertyName("displayName")]
    [JsonPropertyOrder(15)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DisplayName { get; set; }

    /// <summary>The permission the submit was made under (<c>curate</c>, <c>curate:supervised</c> or <c>submit</c>).</summary>
    [JsonPropertyName("permission")]
    [JsonPropertyOrder(20)]
    public required string Permission { get; set; }

    [JsonPropertyName("supervised")]
    [JsonPropertyOrder(30)]
    public bool Supervised { get; set; }

    /// <summary>
    /// Supervisor subjects mapped to a supervised submitter, captured at submit (as on discovery holds).
    /// <c>null</c>/empty: any supervisor may review.
    /// </summary>
    [JsonPropertyName("supervisorSubjects")]
    [JsonPropertyOrder(40)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? SupervisorSubjects { get; set; }
}

public sealed class StagedSubmissionScrapedItem
{
    [JsonPropertyName("title")]
    [JsonPropertyOrder(10)]
    public string? Title { get; set; }

    [JsonPropertyName("description")]
    [JsonPropertyOrder(20)]
    public string? Description { get; set; }

    [JsonPropertyName("showName")]
    [JsonPropertyOrder(30)]
    public string? ShowName { get; set; }

    [JsonPropertyName("publisher")]
    [JsonPropertyOrder(40)]
    public string? Publisher { get; set; }

    /// <summary>Scraped release (UTC). A date-only release is midnight UTC on that date.</summary>
    [JsonPropertyName("release")]
    [JsonPropertyOrder(50)]
    public DateTime? Release { get; set; }

    [JsonPropertyName("duration")]
    [JsonPropertyOrder(60)]
    public TimeSpan? Duration { get; set; }

    [JsonPropertyName("explicit")]
    [JsonPropertyOrder(70)]
    public bool? Explicit { get; set; }

    [JsonPropertyName("madeAsFilm")]
    [JsonPropertyOrder(80)]
    public bool? MadeAsFilm { get; set; }

    [JsonPropertyName("image")]
    [JsonPropertyOrder(90)]
    public Uri? Image { get; set; }

    /// <summary>Service key → URL for every service URL the item carries.</summary>
    [JsonPropertyName("services")]
    [JsonPropertyOrder(100)]
    public Dictionary<string, Uri> Services { get; set; } = new();

    /// <summary>
    /// Detected language and any language-gate hold (proposal §3.2: <c>{ detected, hold }</c>).
    /// A curator decision is still required when <see cref="StagedSubmissionLanguage.Hold"/> is set.
    /// </summary>
    [JsonPropertyName("language")]
    [JsonPropertyOrder(110)]
    public StagedSubmissionLanguage? Language { get; set; }

    /// <summary>
    /// Identity-gate candidates (proposal §3.2: <c>{ candidates }</c>). A curator decision is still
    /// required when <see cref="StagedSubmissionIdentity.Candidates"/> is non-empty.
    /// </summary>
    [JsonPropertyName("identity")]
    [JsonPropertyOrder(120)]
    public StagedSubmissionIdentity? Identity { get; set; }
}

/// <summary>Scraped language plus the language-gate hold, if any. Stored on the staged item so the Add dialog can answer it without a resubmit.</summary>
public sealed class StagedSubmissionLanguage
{
    /// <summary>Detected language code (null = English, as on episodes).</summary>
    [JsonPropertyName("detected")]
    [JsonPropertyOrder(10)]
    public string? Detected { get; set; }

    /// <summary>The language-gate prompt. <c>null</c> when no decision is required.</summary>
    [JsonPropertyName("hold")]
    [JsonPropertyOrder(20)]
    public StagedSubmissionLanguageHold? Hold { get; set; }
}

public sealed class StagedSubmissionLanguageHold
{
    [JsonPropertyName("code")]
    [JsonPropertyOrder(10)]
    public string? Code { get; set; }

    [JsonPropertyName("name")]
    [JsonPropertyOrder(20)]
    public string? Name { get; set; }

    [JsonPropertyName("signals")]
    [JsonPropertyOrder(30)]
    public StagedSubmissionLanguageSignal[] Signals { get; set; } = [];
}

public sealed class StagedSubmissionLanguageSignal
{
    [JsonPropertyName("field")]
    [JsonPropertyOrder(10)]
    public string? Field { get; set; }

    [JsonPropertyName("label")]
    [JsonPropertyOrder(20)]
    public string? Label { get; set; }

    [JsonPropertyName("excerpt")]
    [JsonPropertyOrder(30)]
    public string? Excerpt { get; set; }

    [JsonPropertyName("reason")]
    [JsonPropertyOrder(40)]
    public string? Reason { get; set; }
}

/// <summary>
/// Identity-gate candidates offered to the curator. <see cref="Target"/> and <see cref="Query"/> are
/// written only when a hold is present, so a document with no decision required is just
/// <c>{ "candidates": [] }</c>.
/// </summary>
public sealed class StagedSubmissionIdentity
{
    /// <summary><c>Film</c>, <c>TvShow</c> or <c>TvShowEpisode</c>, when a hold is present.</summary>
    [JsonPropertyName("target")]
    [JsonPropertyOrder(10)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Target { get; set; }

    [JsonPropertyName("query")]
    [JsonPropertyOrder(20)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Query { get; set; }

    [JsonPropertyName("candidates")]
    [JsonPropertyOrder(30)]
    public StagedSubmissionIdentityCandidate[] Candidates { get; set; } = [];
}

public sealed class StagedSubmissionIdentityCandidate
{
    /// <summary>Opaque key sent back as the selected identity.</summary>
    [JsonPropertyName("key")]
    [JsonPropertyOrder(10)]
    public required string Key { get; set; }

    [JsonPropertyName("title")]
    [JsonPropertyOrder(20)]
    public required string Title { get; set; }

    [JsonPropertyName("year")]
    [JsonPropertyOrder(30)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Year { get; set; }

    [JsonPropertyName("kind")]
    [JsonPropertyOrder(40)]
    public required string Kind { get; set; }

    /// <summary><c>tmdb</c>, <c>tvdb</c> or <c>imdb</c>.</summary>
    [JsonPropertyName("source")]
    [JsonPropertyOrder(50)]
    public required string Source { get; set; }

    [JsonPropertyName("tmdbId")]
    [JsonPropertyOrder(60)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TmdbId { get; set; }

    [JsonPropertyName("tvdbId")]
    [JsonPropertyOrder(70)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? TvdbId { get; set; }

    [JsonPropertyName("pageUrl")]
    [JsonPropertyOrder(80)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Uri? PageUrl { get; set; }

    [JsonPropertyName("thumbnailUrl")]
    [JsonPropertyOrder(90)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Uri? ThumbnailUrl { get; set; }

    [JsonPropertyName("description")]
    [JsonPropertyOrder(100)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Description { get; set; }
}

public sealed class StagedSubmissionGuess
{
    [JsonPropertyName("kind")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    [JsonPropertyOrder(10)]
    public ContentKind Kind { get; set; }

    [JsonPropertyName("confidence")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    [JsonPropertyOrder(20)]
    public StagedSubmissionConfidence Confidence { get; set; }

    [JsonPropertyName("reasons")]
    [JsonPropertyOrder(30)]
    public string[] Reasons { get; set; } = [];

    [JsonPropertyName("alternatives")]
    [JsonPropertyOrder(40)]
    public ContentKind[] Alternatives { get; set; } = [];
}

/// <summary>Owner ids derived server-side from the URL (never trusted from the client).</summary>
public sealed class StagedSubmissionOwner
{
    [JsonPropertyName("spotifyShowId")]
    [JsonPropertyOrder(10)]
    public string? SpotifyShowId { get; set; }

    [JsonPropertyName("applePodcastId")]
    [JsonPropertyOrder(20)]
    public long? ApplePodcastId { get; set; }

    [JsonPropertyName("youTubeChannelId")]
    [JsonPropertyOrder(30)]
    public string? YouTubeChannelId { get; set; }

    /// <summary>Show / collection / channel title, used to prefill a new parent's name.</summary>
    [JsonPropertyName("title")]
    [JsonPropertyOrder(40)]
    public string? Title { get; set; }
}

public sealed class StagedSubmissionParent
{
    [JsonPropertyName("mode")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    [JsonPropertyOrder(10)]
    public StagedSubmissionParentMode Mode { get; set; }

    [JsonPropertyName("kind")]
    [JsonPropertyOrder(20)]
    public StagedSubmissionParentKind Kind { get; set; }

    /// <summary>Existing parent id. Set only when <see cref="Mode"/> is Existing.</summary>
    [JsonPropertyName("id")]
    [JsonPropertyOrder(30)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? Id { get; set; }

    [JsonPropertyName("name")]
    [JsonPropertyOrder(40)]
    public string? Name { get; set; }

    /// <summary>Draft for a new parent. Set only when <see cref="Mode"/> is New.</summary>
    [JsonPropertyName("draft")]
    [JsonPropertyOrder(50)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StagedSubmissionParentDraft? Draft { get; set; }

    /// <summary>Candidate parent ids. Set only when <see cref="Mode"/> is Ambiguous.</summary>
    [JsonPropertyName("candidateIds")]
    [JsonPropertyOrder(60)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid[]? CandidateIds { get; set; }
}

public sealed class StagedSubmissionParentDraft
{
    [JsonPropertyName("name")]
    [JsonPropertyOrder(10)]
    public required string Name { get; set; }

    [JsonPropertyName("publisher")]
    [JsonPropertyOrder(20)]
    public string? Publisher { get; set; }

    [JsonPropertyName("language")]
    [JsonPropertyOrder(30)]
    public string? Language { get; set; }
}

public sealed class StagedSubmissionCommit
{
    [JsonPropertyName("kind")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    [JsonPropertyOrder(10)]
    public ContentKind Kind { get; set; }

    [JsonPropertyName("parentKind")]
    [JsonPropertyOrder(20)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StagedSubmissionParentKind? ParentKind { get; set; }

    /// <summary>Pre-allocated (new) or chosen (existing) parent id. <c>null</c> for a film.</summary>
    [JsonPropertyName("parentId")]
    [JsonPropertyOrder(30)]
    public Guid? ParentId { get; set; }

    [JsonPropertyName("parentCreated")]
    [JsonPropertyOrder(40)]
    public bool ParentCreated { get; set; }

    /// <summary>Pre-allocated id of the playable written by the commit.</summary>
    [JsonPropertyName("childId")]
    [JsonPropertyOrder(50)]
    public Guid ChildId { get; set; }

    [JsonPropertyName("committedBy")]
    [JsonPropertyOrder(60)]
    public string? CommittedBy { get; set; }

    [JsonPropertyName("startedAt")]
    [JsonPropertyOrder(70)]
    public DateTime StartedAt { get; set; }

    [JsonPropertyName("completedAt")]
    [JsonPropertyOrder(80)]
    public DateTime? CompletedAt { get; set; }

    /// <summary>Steps finished so far (e.g. <c>parentSaved</c>, <c>childSaved</c>, <c>indexed</c>).</summary>
    [JsonPropertyName("steps")]
    [JsonPropertyOrder(90)]
    public string[] Steps { get; set; } = [];

    [JsonPropertyName("error")]
    [JsonPropertyOrder(100)]
    public string? Error { get; set; }

    /// <summary>
    /// What happened to each stored URL other than the submitted one at commit (#1686: every stored URL is attached,
    /// one outcome per URL). <c>null</c> when the item had only its submitted URL, or was committed before this field.
    /// </summary>
    [JsonPropertyName("urls")]
    [JsonPropertyOrder(110)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StagedSubmissionCommitUrl[]? Urls { get; set; }
}

/// <summary>What happened to one stored URL at commit (#1686). A non-attached URL never undoes the commit.</summary>
public enum StagedSubmissionUrlOutcome
{
    /// <summary>The URL is on the committed item (added through the normal submit path, or already there).</summary>
    Attached = 0,

    /// <summary>The URL already belongs to a different item, so it was left alone.</summary>
    Conflict,

    /// <summary>The submit path found no stored item to add the URL to (it would have created a second item), so nothing was written.</summary>
    NotMatched,

    /// <summary>Attaching threw or was refused; the URL can be added later.</summary>
    Failed
}

public sealed class StagedSubmissionCommitUrl
{
    [JsonPropertyName("url")]
    [JsonPropertyOrder(10)]
    public required string Url { get; set; }

    [JsonPropertyName("outcome")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    [JsonPropertyOrder(20)]
    public StagedSubmissionUrlOutcome Outcome { get; set; }

    [JsonPropertyName("message")]
    [JsonPropertyOrder(30)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Message { get; set; }
}
