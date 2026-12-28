namespace Api.Models;

public sealed record PodcastMergeCommand(Guid TargetId, Guid SourceId);

public sealed record PodcastMergeUndoCommand(Guid TargetId, Guid MergeId);

public sealed record PodcastMergeStatusQuery(Guid TargetId, Guid MergeId);

public enum PodcastMergeEnqueueStatus
{
    Queued,
    BadRequest,
    NotFound,
    Conflict,
    Failed
}

public sealed record PodcastMergeEnqueueResult(
    PodcastMergeEnqueueStatus Status,
    Guid? MergeId = null,
    string? Error = null);
