using RedditPodcastPoster.Models.LateUploads;

namespace Api.Models;

/// <summary>
/// Who is looking at or deciding a held late upload (#2308). <see cref="Supervised"/> takes precedence: a supervised
/// curator's choice is held for a supervisor, and <see cref="Review"/> carries no supervisor rights for them.
/// </summary>
public sealed record LateUploadCaller(
    SupervisionCaller Review,
    bool CanCurate,
    bool Supervised,
    IReadOnlyList<string> SupervisorSubjects);

/// <summary>Route + body of <c>POST LateUploads/{holdId}/decide</c>.</summary>
public sealed record LateUploadDecideRoute(Guid HoldId, LateUploadChoice? Choice, Guid? EpisodeId);

public sealed record LateUploadView(LateUploadHold Hold, bool CanDecide);

public enum LateUploadCommandStatus
{
    Accepted,
    NotFound,
    BadRequest,
    Forbidden,
    Conflict,
    Failed
}

public sealed record LateUploadCommandResult(LateUploadCommandStatus Status, string? Error = null);
