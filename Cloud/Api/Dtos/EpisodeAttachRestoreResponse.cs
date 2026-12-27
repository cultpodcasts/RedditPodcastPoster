using System.Text.Json.Serialization;

namespace Api.Dtos;

/// <summary>Command outcome of an undo-attach. Never the episode or the target (CQRS): the client GETs those.</summary>
public sealed class EpisodeAttachRestoreResponse
{
    [JsonPropertyName("episodeId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? EpisodeId { get; set; }

    [JsonPropertyName("targetId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? TargetId { get; set; }

    [JsonPropertyName("name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; set; }

    [JsonPropertyName("error")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Error { get; set; }

    /// <summary>On 409: AlreadyRestored, NotAttached, Mismatch, IdentityInUse or HeldByAnother.</summary>
    [JsonPropertyName("reason")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Reason { get; set; }

    [JsonPropertyName("failureIndexing")]
    public bool FailureIndexing { get; set; }

    [JsonPropertyName("targetReverted")]
    public bool TargetReverted { get; set; }

    /// <summary>Service keys the target still holds from the attach's merge (not auto-reverted): check them by hand.</summary>
    [JsonPropertyName("unrevertedTargetLinks")]
    public IReadOnlyList<string> UnrevertedTargetLinks { get; set; } = [];

    /// <summary>Subjects of the restored episode the target still holds (not auto-reverted).</summary>
    [JsonPropertyName("unrevertedTargetSubjects")]
    public IReadOnlyList<string> UnrevertedTargetSubjects { get; set; } = [];
}
