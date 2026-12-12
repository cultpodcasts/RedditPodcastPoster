using System.Text.Json.Serialization;
using Api.Contracts;
using RedditPodcastPoster.Models.Serialization;
using RedditPodcastPoster.Models.StagedSubmissions;

namespace Api.Dtos;

/// <summary>
/// Read model for a staged submit (#1685 / S8, read slice). GET and list return this shape only; the submitter's
/// subject and the scraped and guess detail stay server-side until a later slice exposes them.
/// </summary>
[ExportContract]
public sealed class StagedSubmissionDto
{
    [JsonPropertyName("id")]
    public required Guid Id { get; init; }

    [JsonPropertyName("state")]
    public required string State { get; init; }

    [JsonPropertyName("source")]
    public required string Source { get; init; }

    [JsonPropertyName("submittedUrl")]
    public required string SubmittedUrl { get; init; }

    [JsonPropertyName("normalisedUrls")]
    public required string[] NormalisedUrls { get; init; }

    [JsonPropertyName("service")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Service { get; init; }

    [JsonPropertyName("createdAt")]
    public required DateTime CreatedAt { get; init; }

    [JsonPropertyName("updatedAt")]
    public required DateTime UpdatedAt { get; init; }

    [JsonPropertyName("expiresAt")]
    public required DateTime ExpiresAt { get; init; }

    [JsonPropertyName("discardReason")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DiscardReason { get; init; }

    /// <summary>Supervisor return history, oldest first. Who returned it is not exposed.</summary>
    [JsonPropertyName("returns")]
    public required StagedSubmissionReturnDto[] Returns { get; init; }

    public static StagedSubmissionDto From(StagedSubmission submission) => new()
    {
        Id = submission.Id,
        State = submission.State.ToString(),
        Source = submission.Source.ToString(),
        SubmittedUrl = submission.SubmittedUrl.ToString(),
        NormalisedUrls = submission.NormalisedUrls,
        Service = submission.Service,
        CreatedAt = UtcDateTimes.ToUtc(submission.CreatedAt),
        UpdatedAt = UtcDateTimes.ToUtc(submission.UpdatedAt),
        ExpiresAt = UtcDateTimes.ToUtc(submission.ExpiresAt),
        DiscardReason = submission.DiscardReason,
        Returns = submission.Returns
            .Select(r => new StagedSubmissionReturnDto
            {
                ReturnedAt = UtcDateTimes.ToUtc(r.ReturnedAt),
                Reason = r.Reason
            })
            .ToArray()
    };
}

[ExportContract]
public sealed class StagedSubmissionReturnDto
{
    [JsonPropertyName("returnedAt")]
    public required DateTime ReturnedAt { get; init; }

    [JsonPropertyName("reason")]
    public required string Reason { get; init; }
}
