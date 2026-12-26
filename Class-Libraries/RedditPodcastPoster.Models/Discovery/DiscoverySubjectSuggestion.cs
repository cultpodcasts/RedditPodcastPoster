using System.Text.Json.Serialization;

namespace RedditPodcastPoster.Models.Discovery;

/// <summary>
/// An advisory subject the submitting agent thinks matches a discovery result (#1984 / #1995). Stored on the
/// <see cref="DiscoverySubmission"/> per result id. Never applied to the result's subjects, the subject matcher or any
/// episode; a curator can only read it or remove it.
/// </summary>
public sealed class DiscoverySubjectSuggestion
{
    /// <summary>Server-assigned when the submission is held; the handle the curator remove route uses.</summary>
    [JsonPropertyName("id")]
    [JsonPropertyOrder(10)]
    public Guid Id { get; set; }

    [JsonPropertyName("resultId")]
    [JsonPropertyOrder(20)]
    public Guid ResultId { get; set; }

    [JsonPropertyName("subject")]
    [JsonPropertyOrder(30)]
    public required string Subject { get; set; }

    [JsonPropertyName("reason")]
    [JsonPropertyOrder(40)]
    public required string Reason { get; set; }

    /// <summary>Terms found in the source material that led to the suggestion.</summary>
    [JsonPropertyName("matchedTerms")]
    [JsonPropertyOrder(50)]
    public string[] MatchedTerms { get; set; } = [];
}
