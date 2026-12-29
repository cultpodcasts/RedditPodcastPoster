using System.Text.Json.Serialization;
using Api.Contracts;

namespace Api.Dtos;

/// <summary>Query read model of the film move and YouTube-alternate previews (#2167). Nothing is changed. The write removes the podcast episode or news report when it is accepted.</summary>
[ExportContract]
public sealed class PlayableMovePreviewResponse
{
    [JsonPropertyName("wouldBeAccepted")]
    public bool WouldBeAccepted { get; init; }

    [JsonPropertyName("error")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Error { get; init; }

    [JsonPropertyName("targetId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? TargetId { get; init; }

    [JsonPropertyName("targetName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetName { get; init; }

    [JsonPropertyName("createsTarget")]
    public bool CreatesTarget { get; init; }

    [JsonPropertyName("addedServices")]
    public string[] AddedServices { get; init; } = [];

    [JsonPropertyName("addedYouTubeAlternates")]
    public int AddedYouTubeAlternates { get; init; }

    [JsonPropertyName("addedSubjects")]
    public string[] AddedSubjects { get; init; } = [];

    [JsonPropertyName("identityDecision")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SubmitUrlResponse.IdentityDecisionBody? IdentityDecision { get; init; }

    [JsonPropertyName("retryable")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Retryable { get; init; }

    [JsonPropertyName("redirectKey")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RedirectKey { get; init; }

    [JsonPropertyName("redirectTarget")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RedirectTarget { get; init; }
}
