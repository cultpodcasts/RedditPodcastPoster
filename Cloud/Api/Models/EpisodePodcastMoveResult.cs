namespace Api.Models;

public enum EpisodePodcastMoveStatus
{
    Accepted,
    NotFound,
    /// <summary>Ambiguous target name, or the episode already belongs elsewhere unexpectedly.</summary>
    Conflict,
    BadRequest,
    Failed
}

public record EpisodePodcastMoveResult(
    EpisodePodcastMoveStatus Status,
    Guid? TargetPodcastId = null,
    string? TargetPodcastName = null,
    Guid? EpisodeId = null,
    string? SitePath = null,
    string? Error = null,
    bool FailureIndexing = false);
