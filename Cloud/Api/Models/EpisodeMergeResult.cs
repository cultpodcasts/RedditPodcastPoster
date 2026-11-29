namespace Api.Models;

public enum EpisodeMergeStatus
{
    Accepted,
    NotFound,
    Conflict,
    BadRequest,
    Failed
}

/// <summary>
/// Command outcome for merging duplicate episodes into one (RPP #1471). Not the episode read model —
/// the client GETs the target after a 202.
/// </summary>
public record EpisodeMergeResult(
    EpisodeMergeStatus Status,
    Guid? TargetEpisodeId = null,
    IReadOnlyList<Guid>? MergedSourceEpisodeIds = null,
    string? Error = null,
    bool FailureIndexing = false);
