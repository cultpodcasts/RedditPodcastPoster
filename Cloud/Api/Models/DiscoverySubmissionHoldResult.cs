namespace Api.Models;

public enum DiscoverySubmissionHoldStatus
{
    Held,
    Conflict,
    InvalidResultIds,
    InvalidSubjectSuggestions,
    Failed
}

public record DiscoverySubmissionHoldResult(
    DiscoverySubmissionHoldStatus Status,
    Guid? SubmissionId = null,
    IReadOnlyList<Guid>? UnavailableDocumentIds = null,
    IReadOnlyList<Guid>? UnknownResultIds = null,
    IReadOnlyList<string>? SubjectSuggestionErrors = null);
