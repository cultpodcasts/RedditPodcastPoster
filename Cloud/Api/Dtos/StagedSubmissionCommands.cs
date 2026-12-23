using System.Text.Json.Serialization;
using Api.Contracts;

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

/// <summary>Body of POST StagedSubmissions/{id}/discard (proposal §4.2). The reason is required.</summary>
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
