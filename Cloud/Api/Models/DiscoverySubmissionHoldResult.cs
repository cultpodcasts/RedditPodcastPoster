namespace Api.Models;

public enum DiscoverySubmissionHoldStatus
{
    Held,
    Conflict,
    InvalidResultIds,
    InvalidSubjectSuggestions,
    InvalidSubmitterNotes,
    Failed,

    /// <summary>The idempotency key already belongs to a live submission over a different set of reports.</summary>
    IdempotencyKeyReused
}

public record DiscoverySubmissionHoldResult(
    DiscoverySubmissionHoldStatus Status,
    Guid? SubmissionId = null,
    IReadOnlyList<Guid>? UnavailableDocumentIds = null,
    IReadOnlyList<Guid>? UnknownResultIds = null,
    IReadOnlyList<string>? SubjectSuggestionErrors = null,
    IReadOnlyList<string>? SubmitterNoteErrors = null,
    IReadOnlyList<Guid>? ExistingSubmissionIds = null);
