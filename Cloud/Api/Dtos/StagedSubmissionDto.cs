using System.Text.Json.Serialization;
using Api.Contracts;
using RedditPodcastPoster.Models.Serialization;
using RedditPodcastPoster.Models.StagedSubmissions;

namespace Api.Dtos;

/// <summary>
/// Read model for a staged submit (#1685 / S8, read slice). GET and list return this shape only; the submitter's
/// subject, supervisor subjects, decision, commit and claims stay server-side. <c>guess</c>, <c>scraped</c>, <c>owner</c> and
/// <c>proposedParent</c> are exposed for the curator's Add dialog and pending page (#1845).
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

    /// <summary>
    /// The item's Cosmos ETag (#1817): the exact value the write routes validate. Send it back verbatim as <c>If-Match</c> on
    /// approve, return and commit, and as <c>items[].etag</c> on bulk-approve. On the single GET and on every list item.
    /// Omitted when the stored item has none.
    /// </summary>
    [JsonPropertyName("etag")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ETag { get; init; }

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

    /// <summary>Best-guess kind, confidence and reasons. Omitted when the item has no guess.</summary>
    [JsonPropertyName("guess")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StagedSubmissionGuessDto? Guess { get; init; }

    /// <summary>The stored scrape summary (header, form fields, language and identity prompts).</summary>
    [JsonPropertyName("scraped")]
    public required StagedSubmissionScrapedDto Scraped { get; init; }

    /// <summary>Server-derived owner of a platform link. Omitted when the URL has no platform owner.</summary>
    [JsonPropertyName("owner")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StagedSubmissionOwnerDto? Owner { get; init; }

    /// <summary>Proposed parent for a parent-bearing kind. Omitted for a film or when none was proposed.</summary>
    [JsonPropertyName("proposedParent")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StagedSubmissionProposedParentDto? ProposedParent { get; init; }

    /// <summary>Supervisor return history, oldest first. Who returned it is not exposed.</summary>
    [JsonPropertyName("returns")]
    public required StagedSubmissionReturnDto[] Returns { get; init; }

    /// <summary>Maps a stored item. List items pass <c>includeScrapedDescription: false</c> (full text stays on the single GET).</summary>
    public static StagedSubmissionDto From(StagedSubmission submission, bool includeScrapedDescription = true) => new()
    {
        Id = submission.Id,
        State = submission.State.ToString(),
        Source = submission.Source.ToString(),
        SubmittedUrl = submission.SubmittedUrl.ToString(),
        NormalisedUrls = submission.NormalisedUrls,
        ETag = submission.ETag,
        Service = submission.Service,
        CreatedAt = UtcDateTimes.ToUtc(submission.CreatedAt),
        UpdatedAt = UtcDateTimes.ToUtc(submission.UpdatedAt),
        ExpiresAt = UtcDateTimes.ToUtc(submission.ExpiresAt),
        DiscardReason = submission.DiscardReason,
        Guess = submission.Guess is null ? null : StagedSubmissionGuessDto.From(submission.Guess),
        Scraped = StagedSubmissionScrapedDto.From(submission.Scraped, includeScrapedDescription),
        Owner = submission.Owner is null ? null : StagedSubmissionOwnerDto.From(submission.Owner),
        ProposedParent = submission.ProposedParent is null
            ? null
            : StagedSubmissionProposedParentDto.From(submission.ProposedParent),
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
