using System.Text.Json.Serialization;

namespace RedditPodcastPoster.Models.Catalogue;

/// <summary>
/// One change to a playable, held on the playable itself as <c>auditLog</c>, newest last (#1937;
/// <c>docs/playable-audit-log.md</c>). Written only when <c>playableAudit:Enabled</c> is on. It is never published: no DTO, search document,
/// public database file or homepage carries it. Backups do, because they are the stored document.
/// </summary>
public sealed class AuditRecord
{
    [JsonPropertyName("at")]
    public DateTime At { get; set; }

    [JsonPropertyName("actor")]
    public AuditRecordActor Actor { get; set; } = new();

    /// <summary><c>update</c>, <c>moved-in</c>, <c>restored</c>, <c>removed</c> or <c>unremoved</c>.</summary>
    [JsonPropertyName("op")]
    public string Op { get; set; } = string.Empty;

    /// <summary>The agent audit id, on agent writes only.</summary>
    [JsonPropertyName("ref")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Ref { get; set; }

    [JsonPropertyName("fields")]
    public List<AuditFieldChange> Fields { get; set; } = [];

    [JsonPropertyName("truncated")]
    public bool Truncated { get; set; }

    /// <summary>How many field changes were dropped when <see cref="Truncated"/>.</summary>
    [JsonPropertyName("more")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? More { get; set; }
}

/// <summary>Who made a change: a person (token subject only) or a system task.</summary>
public sealed class AuditRecordActor
{
    /// <summary><c>person</c> or <c>system</c>.</summary>
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = string.Empty;

    [JsonPropertyName("subject")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Subject { get; set; }

    [JsonPropertyName("task")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Task { get; set; }

    [JsonPropertyName("clientId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ClientId { get; set; }
}

/// <summary>
/// One changed field: its old and new scalar value when both are small, otherwise only that it changed. A value read
/// back from the document is a <c>JsonElement</c>.
/// </summary>
public sealed class AuditFieldChange
{
    [JsonPropertyName("f")]
    public string Field { get; set; } = string.Empty;

    [JsonPropertyName("b")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public object? Before { get; set; }

    [JsonPropertyName("a")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public object? After { get; set; }

    [JsonPropertyName("changed")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Changed { get; set; }
}
