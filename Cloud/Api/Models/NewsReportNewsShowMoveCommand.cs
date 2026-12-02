namespace Api.Models;

/// <summary>
/// POST newsshow/{newsShowId}/reports/move (#1644): move news reports onto a news show, keeping their ids.
/// Same-organisation reports are a field patch (<c>newsShowId</c> / <c>newsShowName</c>); reports from another
/// organisation move organisations first (via <see cref="NewsReportOrganisationMoveCommand"/>), then attach to the
/// show. A null <see cref="NewsShowId"/> clears the show (move to desk).
/// </summary>
/// <param name="TargetNewsShowId">The news show the reports move to (null = desk / clear the show).</param>
/// <param name="ReportIds">The report ids to move (1-500).</param>
public record NewsReportNewsShowMoveCommand(
    Guid? TargetNewsShowId,
    IReadOnlyList<Guid> ReportIds);

public static class NewsReportNewsShowMoveLimits
{
    /// <summary>Most reports one request moves (one HTTP request, well inside the host timeout).</summary>
    public const int MaxReportsPerRequest = 500;
}

public enum NewsReportNewsShowMoveStatus
{
    Accepted,

    /// <summary>The target show (or a requested report) does not exist.</summary>
    NotFound,

    /// <summary>
    /// A requested id is a TV episode or a film, or its YouTube video is already another report of the target show;
    /// or the show (or its organisation) is being indexed. Nothing written.
    /// </summary>
    Conflict,

    /// <summary>Invalid request: no report ids, an empty id, or a removed target / show.</summary>
    BadRequest,

    /// <summary>A write or the organisation move failed. Reports not yet moved are kept; re-send to resume.</summary>
    Failed
}

/// <summary>
/// Command outcome of a report move to a news show. A re-send resumes: a report already carrying the target show
/// is reported as already moved.
/// </summary>
public record NewsReportNewsShowMoveResult(
    NewsReportNewsShowMoveStatus Status,
    Guid? TargetNewsShowId = null,
    string? TargetNewsShowName = null,
    IReadOnlyList<Guid>? MovedReportIds = null,
    IReadOnlyList<Guid>? AlreadyMovedReportIds = null,
    IReadOnlyList<Guid>? NotFoundReportIds = null,
    IReadOnlyList<Guid>? ConflictReportIds = null,
    string? Error = null)
{
    /// <summary>
    /// True only for a <see cref="NewsReportNewsShowMoveStatus.Conflict"/> that is transient (an organisation or the
    /// show is being indexed): re-send the same request shortly.
    /// </summary>
    public bool Retryable { get; init; }
}
