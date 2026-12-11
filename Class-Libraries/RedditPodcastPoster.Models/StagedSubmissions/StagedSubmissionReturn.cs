using System.Text.Json.Serialization;

namespace RedditPodcastPoster.Models.StagedSubmissions;

/// <summary>
/// One supervisor return of a staged item (#1702): who returned it, when (UTC), and the reason they gave. The reason is
/// required, so a return always records why the item went back to Staged.
/// </summary>
public sealed class StagedSubmissionReturn
{
    [JsonPropertyName("returnedBy")]
    [JsonPropertyOrder(10)]
    public required string ReturnedBySubject { get; set; }

    [JsonPropertyName("returnedAt")]
    [JsonPropertyOrder(20)]
    public DateTime ReturnedAt { get; set; }

    [JsonPropertyName("reason")]
    [JsonPropertyOrder(30)]
    public required string Reason { get; set; }
}
