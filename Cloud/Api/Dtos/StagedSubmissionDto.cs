using System.Text.Json.Serialization;
using Api.Contracts;
using RedditPodcastPoster.Models.Serialization;
using RedditPodcastPoster.Models.StagedSubmissions;

namespace Api.Dtos;

/// <summary>
/// Read model for a staged submit (#1685 / S8, read slice). GET and list return this shape only; the supervisor
/// subjects, decision, commit and claims stay server-side. <c>guess</c>, <c>scraped</c>, <c>owner</c> and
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

    /// <summary>
    /// Who submitted the item (#1867): the opaque Auth0 subject and the permission it was submitted under. Curators, supervised
    /// curators and supervisors only; omitted for a Submitter-only caller. No name or email is stored or exposed.
    /// </summary>
    [JsonPropertyName("submittedBy")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StagedSubmissionSubmittedByDto? SubmittedBy { get; init; }

    /// <summary>
    /// True when a supervisor the submitter has, or an admin, creates the item with an ordinary commit (#2253).
    /// Omitted otherwise.
    /// </summary>
    [JsonPropertyName("supervisorCreates")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? SupervisorCreates { get; init; }

    /// <summary>The submitter's advisory notes on a supervised Discovery pick (#2253). Omitted when none.</summary>
    [JsonPropertyName("submitterNotes")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StagedSubmissionSubmitterNotesDto? SubmitterNotes { get; init; }

    /// <summary>The curator's choices for the episode (#2253). Omitted when none are saved.</summary>
    [JsonPropertyName("choices")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StagedSubmissionChoicesDto? Choices { get; init; }

    /// <summary>What the Discovery card showed (#2333). Only on a Discovery item whose result is still stored.</summary>
    [JsonPropertyName("discovery")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StagedSubmissionDiscoveryDto? Discovery { get; init; }

    /// <summary>
    /// Maps a stored item. List items pass <c>includeScrapedDescription: false</c> (full text stays on the single GET).
    /// <c>includeSubmittedBy</c> is true only for a caller who reads any subject's items (curator or supervisor).
    /// </summary>
    public static StagedSubmissionDto From(
        StagedSubmission submission,
        bool includeScrapedDescription = true,
        bool includeSubmittedBy = false,
        StagedSubmissionDiscoveryDto? discovery = null) => new()
    {
        Discovery = discovery,
        SupervisorCreates = submission.SupervisorCreates,
        Choices = StagedSubmissionChoicesDto.From(submission.Choices),
        SubmitterNotes = StagedSubmissionSubmitterNotesDto.From(submission.SubmitterNotes),
        SubmittedBy = includeSubmittedBy
            ? new StagedSubmissionSubmittedByDto
            {
                Subject = submission.Submitter.Subject,
                DisplayName = submission.Submitter.DisplayName,
                Permission = submission.Submitter.Permission
            }
            : null,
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

/// <summary>The submitter's notes on a supervised Discovery pick (#2253). Advisory; nothing is applied.</summary>
[ExportContract]
public sealed class StagedSubmissionSubmitterNotesDto
{
    [JsonPropertyName("submissionNote")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SubmissionNote { get; init; }

    [JsonPropertyName("confidence")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Confidence { get; init; }

    [JsonPropertyName("note")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Note { get; init; }

    [JsonPropertyName("languageCode")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LanguageCode { get; init; }

    [JsonPropertyName("languageNote")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LanguageNote { get; init; }

    [JsonPropertyName("nonCanonicalSubjects")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? NonCanonicalSubjects { get; init; }

    [JsonPropertyName("suggestedSearchTerms")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? SuggestedSearchTerms { get; init; }

    [JsonPropertyName("flaggedWrongSubjects")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StagedSubmissionFlaggedSubjectDto[]? FlaggedWrongSubjects { get; init; }

    [JsonPropertyName("subjectSuggestions")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StagedSubmissionSubjectSuggestionDto[]? SubjectSuggestions { get; init; }

    public static StagedSubmissionSubmitterNotesDto? From(StagedSubmitterNotes? notes) =>
        notes is null
            ? null
            : new StagedSubmissionSubmitterNotesDto
            {
                SubmissionNote = notes.SubmissionNote,
                Confidence = notes.Item?.Confidence,
                Note = notes.Item?.Note,
                LanguageCode = notes.Item?.LanguageCode,
                LanguageNote = notes.Item?.LanguageNote,
                NonCanonicalSubjects = notes.Item?.NonCanonicalSubjects,
                SuggestedSearchTerms = notes.Item?.SuggestedSearchTerms,
                FlaggedWrongSubjects = notes.Item?.FlaggedWrongSubjects?
                    .Select(x => new StagedSubmissionFlaggedSubjectDto { Subject = x.Subject, Reason = x.Reason })
                    .ToArray(),
                SubjectSuggestions = notes.SubjectSuggestions?
                    .Select(x => new StagedSubmissionSubjectSuggestionDto
                    {
                        Subject = x.Subject, Reason = x.Reason, MatchedTerms = x.MatchedTerms
                    })
                    .ToArray()
            };
}

[ExportContract]
public sealed class StagedSubmissionFlaggedSubjectDto
{
    [JsonPropertyName("subject")]
    public required string Subject { get; init; }

    [JsonPropertyName("reason")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Reason { get; init; }
}

[ExportContract]
public sealed class StagedSubmissionSubjectSuggestionDto
{
    [JsonPropertyName("subject")]
    public required string Subject { get; init; }

    [JsonPropertyName("reason")]
    public required string Reason { get; init; }

    [JsonPropertyName("matchedTerms")]
    public required string[] MatchedTerms { get; init; }
}

[ExportContract]
public sealed class StagedSubmissionReturnDto
{
    [JsonPropertyName("returnedAt")]
    public required DateTime ReturnedAt { get; init; }

    [JsonPropertyName("reason")]
    public required string Reason { get; init; }
}

/// <summary>
/// The submitter of a staged item as a curator or supervisor sees it (#1867): subject, permission and the display name
/// set for them (#2214). Never the account's name or email.
/// </summary>
[ExportContract]
public sealed class StagedSubmissionSubmittedByDto
{
    /// <summary>Opaque Auth0 subject of the submitter (a stable identifier, not a name or email).</summary>
    [JsonPropertyName("subject")]
    public required string Subject { get; init; }

    /// <summary>The submitter's display name (#2214). Absent when none is set: show the id.</summary>
    [JsonPropertyName("displayName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DisplayName { get; init; }

    /// <summary>The permission the submit was made under: <c>curate</c>, <c>curate:supervised</c> or <c>submit</c>.</summary>
    [JsonPropertyName("permission")]
    public required string Permission { get; init; }
}
