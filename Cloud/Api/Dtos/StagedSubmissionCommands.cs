using RedditPodcastPoster.UrlSubmission.Staging;
using System.Text.Json.Serialization;
using Api.Contracts;
using RedditPodcastPoster.Models.StagedSubmissions;

namespace Api.Dtos;

/// <summary>
/// Body of POST StagedSubmissions/{id}/commit (#1685 / S8, proposal §4.2). Sent with <c>If-Match</c> set to the
/// item's ETag. Every property is optional on the wire (#1861): a Film sends only <c>kind</c>.
/// </summary>
[ExportContract]
public sealed class StagedSubmissionCommitRequest
{
    /// <summary>The content kind the curator chose, by name (<c>Episode</c>, <c>TvShowEpisode</c>, <c>Film</c> or <c>NewsReport</c>).</summary>
    [JsonPropertyName("kind")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Kind { get; set; }

    [JsonPropertyName("parent")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StagedSubmissionCommitParent? Parent { get; set; }

    [JsonPropertyName("edits")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StagedSubmissionCommitEdits? Edits { get; set; }

    /// <summary>The language gate answer: <c>add</c>, <c>continue</c> or <c>cancel</c>.</summary>
    [JsonPropertyName("languageDecision")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LanguageDecision { get; set; }

    /// <summary>The identity gate answer: <c>select</c>, <c>continue</c> or <c>cancel</c>.</summary>
    [JsonPropertyName("identityDecision")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? IdentityDecision { get; set; }
}

/// <summary>The parent: <c>existing</c> by id, or <c>new</c> with a draft name.</summary>
public sealed class StagedSubmissionCommitParent
{
    [JsonPropertyName("mode")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Mode { get; set; }

    [JsonPropertyName("id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? Id { get; set; }

    [JsonPropertyName("draft")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StagedSubmissionCommitDraft? Draft { get; set; }
}

public sealed class StagedSubmissionCommitDraft
{
    [JsonPropertyName("name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; set; }
}

public sealed class StagedSubmissionCommitEdits
{
    [JsonPropertyName("title")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Title { get; set; }

    [JsonPropertyName("description")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Description { get; set; }
}

/// <summary>Body of POST StagedSubmissions/promote (#2019): the signed-out queue URL, and nothing else from the row.</summary>
[ExportContract]
public sealed class StagedSubmissionPromoteRequest
{
    [JsonPropertyName("url")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Url { get; set; }
}

/// <summary>
/// The command outcome of a promote (#2019): <c>Staged</c>, <c>AlreadyStaged</c>, <c>AlreadyInCatalogue</c>,
/// <c>Rejected</c> or <c>InProgress</c>. <c>staged</c> is sent for the first two only. Never the document.
/// </summary>
[ExportContract]
public sealed class StagedSubmissionPromoteOutcomeDto
{
    [JsonPropertyName("outcome")]
    public required string Outcome { get; init; }

    [JsonPropertyName("staged")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SubmitUrlStagedBody? Staged { get; init; }

    [JsonPropertyName("message")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Message { get; init; }
}

/// <summary>
/// What a signed-out queue URL is, and what promoting it would do (#2172): answered by POST
/// StagedSubmissions/promote/preview, which writes nothing.
/// </summary>
[ExportContract]
public sealed class StagedSubmissionPromotePreviewResponse
{
    /// <summary><c>NewItem</c>, <c>AlreadyInCatalogue</c>, <c>AlreadyAwaitingReview</c>, <c>Rejected</c> or <c>Unknown</c>.</summary>
    [JsonPropertyName("outcome")]
    public required string Outcome { get; init; }

    /// <summary>False when the link's details could not be read; <c>message</c> says why.</summary>
    [JsonPropertyName("readable")]
    public bool Readable { get; init; }

    [JsonPropertyName("title")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Title { get; init; }

    /// <summary>Podcast, show, channel or publisher name.</summary>
    [JsonPropertyName("publisher")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Publisher { get; init; }

    [JsonPropertyName("thumbnail")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Uri? Thumbnail { get; init; }

    [JsonPropertyName("contentKind")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ContentKindDto? ContentKind { get; init; }

    /// <summary>The stored item holding the link, for <c>AlreadyInCatalogue</c>.</summary>
    [JsonPropertyName("existing")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StagedSubmissionPromotePreviewItem? Existing { get; init; }

    /// <summary>A direct submit would add this link to <c>existing</c>. A promote never does.</summary>
    [JsonPropertyName("submitWouldAddLink")]
    public bool SubmitWouldAddLink { get; init; }

    /// <summary>Where a <c>NewItem</c> would be filed.</summary>
    [JsonPropertyName("parent")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StagedSubmissionPromotePreviewParent? Parent { get; init; }

    [JsonPropertyName("stagedSubmissionId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? StagedSubmissionId { get; init; }

    /// <summary>Questions asked at commit: <c>language</c>, <c>identity</c>.</summary>
    [JsonPropertyName("needsAnswers")]
    public string[] NeedsAnswers { get; init; } = [];

    [JsonPropertyName("message")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Message { get; init; }
}

[ExportContract]
public sealed class StagedSubmissionPromotePreviewItem
{
    [JsonPropertyName("id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? Id { get; init; }

    [JsonPropertyName("title")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Title { get; init; }

    [JsonPropertyName("parentName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ParentName { get; init; }
}

[ExportContract]
public sealed class StagedSubmissionPromotePreviewParent
{
    /// <summary><c>Existing</c>, <c>New</c> or <c>Ambiguous</c>.</summary>
    [JsonPropertyName("mode")]
    public required string Mode { get; init; }

    /// <summary><c>Podcast</c>, <c>TvShow</c>, <c>NewsOrganisation</c> or <c>NewsShow</c>.</summary>
    [JsonPropertyName("kind")]
    public required string Kind { get; init; }

    [JsonPropertyName("id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? Id { get; init; }

    [JsonPropertyName("name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init; }
}

/// <summary>Body of POST StagedSubmissions/{id}/discard (proposal §4.2). The reason is optional.</summary>
public sealed class StagedSubmissionDiscardRequest
{
    [JsonPropertyName("reason")]
    public string? Reason { get; set; }
}

/// <summary>The command outcome of a commit: the outcome, the ids written, and a refusal message. Never the document.</summary>
[ExportContract]
public sealed class StagedSubmissionCommitOutcomeDto
{
    [JsonPropertyName("outcome")]
    public required string Outcome { get; init; }

    [JsonPropertyName("kind")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Kind { get; init; }

    [JsonPropertyName("parentId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? ParentId { get; init; }

    [JsonPropertyName("childId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? ChildId { get; init; }

    /// <summary>
    /// On a claimed-owner refusal (the new parent's owner already belongs to a podcast or another parent): the id of the one
    /// claimant (#1861), so the client can link to it. Absent otherwise, and when several hold the owner.
    /// </summary>
    [JsonPropertyName("claimantId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? ClaimantId { get; init; }

    /// <summary>What <c>claimantId</c> is: <c>Podcast</c>, <c>TvShow</c>, <c>NewsOrganisation</c> or <c>NewsShow</c>. Absent with no claimant id.</summary>
    [JsonPropertyName("claimantKind")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ClaimantKind { get; init; }

    [JsonPropertyName("parentCreated")]
    public bool ParentCreated { get; init; }

    [JsonPropertyName("message")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Message { get; init; }

    /// <summary>
    /// One outcome per stored URL other than the submitted one (#1686): <c>Attached</c>, <c>Conflict</c>, <c>NotMatched</c>
    /// or <c>Failed</c>. A URL that is not attached never undoes the commit. Absent when the item had only one URL.
    /// </summary>
    [JsonPropertyName("urls")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<StagedSubmissionCommitUrlDto>? Urls { get; init; }
}

/// <summary>The commit outcome of one stored URL (#1686). Not a read model: the caller GETs the item for its URLs.</summary>
public sealed class StagedSubmissionCommitUrlDto
{
    [JsonPropertyName("url")]
    public required string Url { get; init; }

    [JsonPropertyName("outcome")]
    public required string Outcome { get; init; }

    [JsonPropertyName("message")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Message { get; init; }
}

/// <summary>
/// Body of POST StagedSubmissions/bulk-approve (#1802, slice B of #1686): the items a supervisor approves, each with the
/// ETag (the single-item <c>If-Match</c> value) the supervisor saw. At most 50 distinct items per call. Not an
/// <c>[ExportContract]</c> type yet, like the single commit DTOs: the TypeScript shape follows with the Api forward (Api#351).
/// </summary>
public sealed class StagedSubmissionBulkApproveRequest
{
    [JsonPropertyName("items")]
    public StagedSubmissionBulkApproveRequestItem[]? Items { get; set; }
}

/// <summary>One item to approve. A blank <c>etag</c> is not forced: that item is reported as a conflict and nothing is committed.</summary>
public sealed class StagedSubmissionBulkApproveRequestItem
{
    [JsonPropertyName("id")]
    public Guid Id { get; set; }

    [JsonPropertyName("etag")]
    public string? ETag { get; set; }
}

/// <summary>
/// One row of POST StagedSubmissions/commit-high-confidence. A committed row carries the ids of what was added, as a
/// single Add does, so the client can offer Review / Edit (#2340).
/// </summary>
[ExportContract]
public sealed class StagedSubmissionBulkCommitItemDto
{
    [JsonPropertyName("stagedSubmissionId")]
    public required Guid StagedSubmissionId { get; init; }

    /// <summary>The commit outcome; null when the item was skipped.</summary>
    [JsonPropertyName("outcome")]
    public string? Outcome { get; init; }

    /// <summary>True only when the item is now committed.</summary>
    [JsonPropertyName("committed")]
    public required bool Committed { get; init; }

    /// <summary>True when the item was not attempted and stays staged.</summary>
    [JsonPropertyName("skipped")]
    public required bool Skipped { get; init; }

    [JsonPropertyName("reason")]
    public string? Reason { get; init; }

    [JsonPropertyName("kind")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Kind { get; init; }

    [JsonPropertyName("parentId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? ParentId { get; init; }

    [JsonPropertyName("childId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? ChildId { get; init; }

    /// <summary>Whether this item's commit created the parent. Omitted on a skipped row.</summary>
    [JsonPropertyName("parentCreated")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ParentCreated { get; init; }

    public static StagedSubmissionBulkCommitItemDto From(StagedBulkCommitItem item) => new()
    {
        StagedSubmissionId = item.StagedSubmissionId,
        Outcome = item.Outcome?.Outcome.ToString(),
        Committed = item.Succeeded,
        Skipped = !item.Attempted,
        Reason = item.SkippedReason ?? item.Outcome?.Message,
        Kind = item.Outcome?.Kind?.ToString(),
        ParentId = item.Outcome?.ParentId,
        ChildId = item.Outcome?.ChildId,
        ParentCreated = item.Outcome?.ParentCreated
    };
}

/// <summary>The command outcome of a bulk approve: one outcome per item and the count that committed. Never the documents.</summary>
public sealed class StagedSubmissionBulkApproveResponse
{
    [JsonPropertyName("items")]
    public required IReadOnlyList<StagedSubmissionBulkApproveItemDto> Items { get; init; }

    /// <summary>How many items are now committed; a conflict, refusal or failure is not counted (#1749).</summary>
    [JsonPropertyName("committed")]
    public required int Committed { get; init; }

    /// <summary>How many items were attempted and not committed (conflict, refusal, failure). Not the ones in <c>notAttempted</c>.</summary>
    [JsonPropertyName("notCommitted")]
    public required int NotCommitted { get; init; }

    /// <summary>How many items the time budget left unstarted (outcome <c>NotAttempted</c>): resend only those, with the same ETags.</summary>
    [JsonPropertyName("notAttempted")]
    public required int NotAttempted { get; init; }
}

public sealed class StagedSubmissionBulkApproveItemDto
{
    [JsonPropertyName("id")]
    public required Guid Id { get; init; }

    /// <summary>True only when this item is now committed.</summary>
    [JsonPropertyName("committed")]
    public required bool Committed { get; init; }

    /// <summary>The single-item approve outcome: the same shape <c>POST StagedSubmissions/{id}/approve</c> answers, including per-URL outcomes.</summary>
    [JsonPropertyName("result")]
    public required StagedSubmissionCommitOutcomeDto Result { get; init; }
}

/// <summary>
/// The curator's choices for the episode a staged item creates (#2253): the body of
/// PUT StagedSubmissions/{id}/choices (with <c>If-Match</c>), which replaces the whole set, and the <c>choices</c>
/// property of the item.
/// </summary>
[ExportContract]
public sealed class StagedSubmissionChoicesDto
{
    [JsonPropertyName("keepAsPodcast")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? KeepAsPodcast { get; set; }

    [JsonPropertyName("addSubjects")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? AddSubjects { get; set; }

    [JsonPropertyName("removeSubjects")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? RemoveSubjects { get; set; }

    [JsonPropertyName("searchTerms")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? SearchTerms { get; set; }

    [JsonPropertyName("language")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Language { get; set; }

    public StagedSubmissionChoices ToModel() => new()
    {
        KeepAsPodcast = KeepAsPodcast == true,
        AddSubjects = AddSubjects ?? [],
        RemoveSubjects = RemoveSubjects ?? [],
        SearchTerms = SearchTerms ?? [],
        Language = Language
    };

    public static StagedSubmissionChoicesDto? From(StagedSubmissionChoices? choices) =>
        choices is null
            ? null
            : new StagedSubmissionChoicesDto
            {
                KeepAsPodcast = choices.KeepAsPodcast,
                AddSubjects = choices.AddSubjects,
                RemoveSubjects = choices.RemoveSubjects,
                SearchTerms = choices.SearchTerms,
                Language = choices.Language
            };
}
