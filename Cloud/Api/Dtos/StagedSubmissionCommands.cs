using System.Text.Json.Serialization;

namespace Api.Dtos;

/// <summary>
/// Body of POST StagedSubmissions/{id}/commit (#1685 / S8, proposal §4.2). Sent with <c>If-Match</c> set to the
/// item's ETag. Not an <c>[ExportContract]</c> type yet: the TypeScript and OpenAPI shapes are a follow-up.
/// </summary>
public sealed class StagedSubmissionCommitRequest
{
    /// <summary>The content kind the curator chose, by name (for example <c>PodcastEpisode</c>).</summary>
    [JsonPropertyName("kind")]
    public string? Kind { get; set; }

    [JsonPropertyName("parent")]
    public StagedSubmissionCommitParent? Parent { get; set; }

    [JsonPropertyName("edits")]
    public StagedSubmissionCommitEdits? Edits { get; set; }

    /// <summary>The language gate answer: <c>add</c>, <c>continue</c> or <c>cancel</c>.</summary>
    [JsonPropertyName("languageDecision")]
    public string? LanguageDecision { get; set; }

    /// <summary>The identity gate answer: <c>select</c>, <c>continue</c> or <c>cancel</c>.</summary>
    [JsonPropertyName("identityDecision")]
    public string? IdentityDecision { get; set; }
}

/// <summary>The parent: <c>existing</c> by id, or <c>new</c> with a draft name.</summary>
public sealed class StagedSubmissionCommitParent
{
    [JsonPropertyName("mode")]
    public string? Mode { get; set; }

    [JsonPropertyName("id")]
    public Guid? Id { get; set; }

    [JsonPropertyName("draft")]
    public StagedSubmissionCommitDraft? Draft { get; set; }
}

public sealed class StagedSubmissionCommitDraft
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }
}

public sealed class StagedSubmissionCommitEdits
{
    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }
}

/// <summary>Body of POST StagedSubmissions/{id}/discard (proposal §4.2). The reason is required.</summary>
public sealed class StagedSubmissionDiscardRequest
{
    [JsonPropertyName("reason")]
    public string? Reason { get; set; }
}

/// <summary>The command outcome of a commit: the outcome, the ids written, and a refusal message. Never the document.</summary>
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
