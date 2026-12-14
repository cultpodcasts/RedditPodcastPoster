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
