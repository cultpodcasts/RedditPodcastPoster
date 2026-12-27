using System.Text.Json.Serialization;
using Api.Contracts;
using RedditPodcastPoster.UrlSubmission.Staging;

namespace Api.Dtos;

/// <summary>
/// The acknowledgement of a staged submit (<c>X-Submit-Staging</c>, #1813): <c>{ staged: { id, kind, confidence } }</c>
/// only. A command returns no resource (CQRS): the client GETs <c>StagedSubmissions/{id}</c>.
/// </summary>
[ExportContract]
public sealed class SubmitUrlStagedResponse(SubmitUrlStagedBody staged)
{
    [JsonPropertyName("staged")]
    public SubmitUrlStagedBody Staged { get; } = staged;

    public static SubmitUrlStagedResponse From(StageOutcome outcome) =>
        new(new SubmitUrlStagedBody(
            outcome.StagedSubmissionId!.Value,
            outcome.Guess!.Kind.ToString(),
            outcome.Guess.Confidence.ToString()));
}

public sealed class SubmitUrlStagedBody(Guid id, string kind, string confidence)
{
    [JsonPropertyName("id")]
    public Guid Id { get; } = id;

    /// <summary><c>Episode</c>, <c>TvShowEpisode</c>, <c>Film</c> or <c>NewsReport</c>, as on the staged document.</summary>
    [JsonPropertyName("kind")]
    public string Kind { get; } = kind;

    /// <summary><c>Low</c>, <c>Medium</c> or <c>High</c>, as on the staged document.</summary>
    [JsonPropertyName("confidence")]
    public string Confidence { get; } = confidence;
}
