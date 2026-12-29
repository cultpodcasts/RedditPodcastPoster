using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Discovery;

namespace RedditPodcastPoster.Models.StagedSubmissions;

/// <summary>
/// What a supervised submitter said about a picked Discovery card (#2253). Advisory: nothing here is applied to the
/// item until a curator chooses it.
/// </summary>
public sealed class StagedSubmitterNotes
{
    /// <summary>The note on the whole submit; the same on every item of that submit.</summary>
    [JsonPropertyName("submissionNote")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SubmissionNote { get; set; }

    [JsonPropertyName("item")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DiscoverySubmitterItem? Item { get; set; }

    [JsonPropertyName("subjectSuggestions")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DiscoverySubjectSuggestion[]? SubjectSuggestions { get; set; }
}
