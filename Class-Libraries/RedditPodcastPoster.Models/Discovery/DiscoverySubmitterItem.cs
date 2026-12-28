using System.Text.Json.Serialization;

namespace RedditPodcastPoster.Models.Discovery;

/// <summary>
/// What the submitter learned about one result (#2215). Advisory only: none of it is applied to an episode, and a
/// non-canonical subject or search term never creates a subject.
/// </summary>
public sealed class DiscoverySubmitterItem
{
    [JsonPropertyName("resultId")]
    [JsonPropertyOrder(10)]
    public Guid ResultId { get; set; }

    /// <summary><c>keep</c> or <c>borderline</c>.</summary>
    [JsonPropertyName("confidence")]
    [JsonPropertyOrder(20)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Confidence { get; set; }

    [JsonPropertyName("note")]
    [JsonPropertyOrder(30)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Note { get; set; }

    [JsonPropertyName("languageCode")]
    [JsonPropertyOrder(40)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LanguageCode { get; set; }

    [JsonPropertyName("languageNote")]
    [JsonPropertyOrder(50)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LanguageNote { get; set; }

    [JsonPropertyName("nonCanonicalSubjects")]
    [JsonPropertyOrder(60)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? NonCanonicalSubjects { get; set; }

    [JsonPropertyName("suggestedSearchTerms")]
    [JsonPropertyOrder(70)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? SuggestedSearchTerms { get; set; }

    [JsonPropertyName("flaggedWrongSubjects")]
    [JsonPropertyOrder(80)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DiscoveryFlaggedSubject[]? FlaggedWrongSubjects { get; set; }
}

/// <summary>A subject the submitter thinks was matched wrongly.</summary>
public sealed class DiscoveryFlaggedSubject
{
    [JsonPropertyName("subject")]
    [JsonPropertyOrder(10)]
    public required string Subject { get; set; }

    [JsonPropertyName("reason")]
    [JsonPropertyOrder(20)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Reason { get; set; }
}
