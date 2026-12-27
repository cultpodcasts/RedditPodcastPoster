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
/// <para>
/// <see cref="MergedSourceEpisodeIds"/> is set only on <see cref="EpisodeMergeStatus.Accepted"/> (sources
/// retired). A <see cref="FailureIndexing"/> 500 keeps sources in Cosmos and omits that list.
/// </para>
/// </summary>
public record EpisodeMergeResult(
    EpisodeMergeStatus Status,
    Guid? TargetEpisodeId = null,
    IReadOnlyList<Guid>? MergedSourceEpisodeIds = null,
    string? Error = null,
    bool FailureIndexing = false);
