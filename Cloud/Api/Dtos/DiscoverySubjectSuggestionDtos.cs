using System.Text.Json.Serialization;

namespace Api.Dtos;

/// <summary>One advisory subject suggestion on the supervised POST DiscoveryCuration body.</summary>
public class DiscoverySubjectSuggestionRequest
{
    [JsonPropertyName("resultId")]
    public Guid ResultId { get; set; }

    [JsonPropertyName("subject")]
    public string? Subject { get; set; }

    [JsonPropertyName("reason")]
    public string? Reason { get; set; }

    /// <summary>Terms found in the source material; required (may be empty).</summary>
    [JsonPropertyName("matchedTerms")]
    public string?[]? MatchedTerms { get; set; }
}

/// <summary>An advisory subject suggestion on a result. Never applied to the result's subjects.</summary>
public class DiscoverySubjectSuggestionDto
{
    /// <summary>Handle for DELETE DiscoverySubmissions/{submissionId}/subject-suggestions/{id}.</summary>
    [JsonPropertyName("id")]
    [JsonPropertyOrder(10)]
    public required Guid Id { get; set; }

    [JsonPropertyName("subject")]
    [JsonPropertyOrder(20)]
    public required string Subject { get; set; }

    [JsonPropertyName("reason")]
    [JsonPropertyOrder(30)]
    public required string Reason { get; set; }

    [JsonPropertyName("matchedTerms")]
    [JsonPropertyOrder(40)]
    public required string[] MatchedTerms { get; set; }
}
