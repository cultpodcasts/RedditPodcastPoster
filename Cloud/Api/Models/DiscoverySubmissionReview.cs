using RedditPodcastPoster.Models.Discovery;

namespace Api.Models;

/// <summary>Who is calling the supervision endpoints, derived from token permissions.</summary>
public sealed record SupervisionCaller(string Subject, bool IsAdmin, bool IsSupervisor)
{
    public bool CanSuperviseAny => IsAdmin || IsSupervisor;
}

public sealed record DiscoverySubmissionItemCommentModel(Guid ResultId, string Comment);

/// <summary>Supervisor's draft review. <c>null</c> members are left unchanged.</summary>
public sealed class DiscoverySubmissionReviewRequest
{
    public required string ETag { get; init; }
    public string? ReportComment { get; init; }
    public IReadOnlyList<DiscoverySubmissionItemCommentModel>? ItemComments { get; init; }
    public Guid[]? AcceptedResultIds { get; init; }
}

public sealed class DiscoverySubmissionApplyRequest
{
    public required string ETag { get; init; }

    /// <summary>Final accepted set; when <c>null</c> the saved review set (or else the submitter's set) is used.</summary>
    public Guid[]? AcceptedResultIds { get; init; }

    /// <summary>Discovery result id to <c>add</c> or <c>continue</c> after an unsupported-language prompt.</summary>
    public Dictionary<Guid, string>? LanguageDecisions { get; init; }

    public Dictionary<Guid, string>? IdentityDecisions { get; init; }

    public Dictionary<Guid, string>? SelectedIdentityKeys { get; init; }

    public Dictionary<Guid, string>? KindDecisions { get; init; }

    public Dictionary<Guid, string>? SelectedKindKeys { get; init; }
}

public sealed class DiscoverySubmissionRetryRequest
{
    public required string ETag { get; init; }

    /// <summary>Failed items to abandon (not retried) so the submission can close.</summary>
    public Guid[]? AbandonResultIds { get; init; }

    /// <summary>Discovery result id to <c>add</c> or <c>continue</c> after an unsupported-language prompt.</summary>
    public Dictionary<Guid, string>? LanguageDecisions { get; init; }

    public Dictionary<Guid, string>? IdentityDecisions { get; init; }

    public Dictionary<Guid, string>? SelectedIdentityKeys { get; init; }

    public Dictionary<Guid, string>? KindDecisions { get; init; }

    public Dictionary<Guid, string>? SelectedKindKeys { get; init; }
}

public sealed class DiscoverySubmissionReleaseRequest
{
    public required string ETag { get; init; }
    public string? Reason { get; init; }
}

public sealed class DiscoverySubmissionSetStateRequest
{
    public required string Status { get; init; }
    public required string ETag { get; init; }
    public string? Reason { get; init; }
}

public sealed class DiscoveryReportReleaseRequest
{
    public string? Reason { get; init; }
}

public sealed record DiscoverySubjectSuggestionRoute(Guid SubmissionId, Guid SuggestionId);

public sealed record DiscoverySubmissionReviewRoute<T>(Guid SubmissionId, T Request);

public enum DiscoverySubmissionCommandStatus
{
    Ok,

    /// <summary>
    /// Apply / retry passed its preflight and the ingest is queued (HTTP 202). The submission stays Applying until the
    /// worker records the outcome; poll <c>GET discovery-submissions/{id}</c> (#1415).
    /// </summary>
    Accepted,
    NotFound,
    Forbidden,

    /// <summary>ETag mismatch, wrong lifecycle state, or held reports no longer held for this submission.</summary>
    Conflict,

    /// <summary>Accepted ids outside the held reports, a missing or unrecognised kind key, or malformed comments.</summary>
    Invalid,

    /// <summary>Apply ran and failed; submission is ApplyFailed and its reports remain PendingSupervisor.</summary>
    ApplyFailed,

    /// <summary>Nothing was created; the caller must answer an unsupported-language prompt. Submission is not left Applying.</summary>
    LanguageDecisionRequired,

    /// <summary>Nothing was created; the caller must confirm or skip a kind suggestion. Submission is not left Applying.</summary>
    KindDecisionRequired,

    /// <summary>Nothing was created; the caller must pick an authority identity. Submission is not left Applying.</summary>
    IdentityDecisionRequired
}

public sealed record DiscoverySubmissionCommandResult(
    DiscoverySubmissionCommandStatus Status,
    string? Message = null,
    string? ETag = null,
    DiscoverySubmissionStatus? SubmissionStatus = null,
    DiscoverySubmissionDiff? Diff = null,
    DiscoverySubmitOutcome? Outcome = null,
    IReadOnlyList<Guid>? InvalidIds = null,
    IReadOnlyList<DiscoverySubmissionItemOutcome>? ItemOutcomes = null);

public sealed record DiscoverySubmissionDiff(Guid[] Added, Guid[] Removed);

/// <summary>Read model for one submission, with the full held reports so a supervisor can rework it.</summary>
public sealed record DiscoverySubmissionDetail(
    DiscoverySubmission Submission,
    IReadOnlyList<DiscoveryResultsDocument> Reports,
    IReadOnlyDictionary<Guid, DiscoveryPodcastInfo> Podcasts,
    bool CanReview);

public sealed record DiscoverySubmissionList(
    IReadOnlyList<DiscoverySubmission> Submissions,
    int PendingCount,
    bool IsSupervisorView);

public enum DiscoverySubmissionQueryStatus
{
    Ok,
    NotFound,
    Forbidden,
    Failed
}

public sealed record DiscoverySubmissionQueryResult<T>(DiscoverySubmissionQueryStatus Status, T? Value = default);

/// <param name="Queued">Held submissions queued for conversion.</param>
/// <param name="NotQueued">Held submissions that changed or could not be queued; run the command again.</param>
/// <param name="NeedsAttention">Submissions part-way through an apply, which are not converted.</param>
public sealed record DiscoverySubmissionConversionResult(
    DiscoverySubmissionCommandStatus Status,
    int Queued = 0,
    int NotQueued = 0,
    int NeedsAttention = 0);
