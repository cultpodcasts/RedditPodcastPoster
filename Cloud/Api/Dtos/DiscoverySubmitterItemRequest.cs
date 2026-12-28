using System.Text.Json.Serialization;

namespace Api.Dtos;

/// <summary>The submitter's notes on one result, on the supervised POST DiscoveryCuration body (#2215).</summary>
public class DiscoverySubmitterItemRequest
{
    [JsonPropertyName("resultId")]
    public Guid ResultId { get; set; }

    [JsonPropertyName("confidence")]
    public string? Confidence { get; set; }

    [JsonPropertyName("note")]
    public string? Note { get; set; }

    [JsonPropertyName("languageCode")]
    public string? LanguageCode { get; set; }

    [JsonPropertyName("languageNote")]
    public string? LanguageNote { get; set; }

    [JsonPropertyName("nonCanonicalSubjects")]
    public string?[]? NonCanonicalSubjects { get; set; }

    [JsonPropertyName("suggestedSearchTerms")]
    public string?[]? SuggestedSearchTerms { get; set; }

    [JsonPropertyName("flaggedWrongSubjects")]
    public DiscoveryFlaggedSubjectRequest?[]? FlaggedWrongSubjects { get; set; }
}

public class DiscoveryFlaggedSubjectRequest
{
    [JsonPropertyName("subject")]
    public string? Subject { get; set; }

    [JsonPropertyName("reason")]
    public string? Reason { get; set; }
}
