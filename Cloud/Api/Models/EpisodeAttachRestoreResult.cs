namespace Api.Models;

public enum EpisodeAttachRestoreStatus
{
    Accepted,
    NotFound,
    BadRequest,
    Conflict,
    Failed
}

/// <summary>Why a request was refused with 409.</summary>
public enum EpisodeAttachRestoreReason
{
    None,
    /// <summary>The episode row exists and the target holds no proof: nothing to undo.</summary>
    AlreadyRestored,
    /// <summary>The target holds no alternate or trailer for the episode.</summary>
    NotAttached,
    /// <summary>The target's alternate or trailer is not the supplied row's.</summary>
    Mismatch,
    /// <summary>The episode id is already a TV episode, film or news report (a move, not an attach).</summary>
    IdentityInUse,
    /// <summary>A YouTube id of the row is held by another catalogue item.</summary>
    HeldByAnother
}

public sealed record EpisodeAttachRestoreResult(
    EpisodeAttachRestoreStatus Status,
    Guid? EpisodeId = null,
    Guid? TargetId = null,
    string? Name = null,
    string? Error = null,
    EpisodeAttachRestoreReason Reason = EpisodeAttachRestoreReason.None,
    bool FailureIndexing = false,
    bool TargetReverted = false,
    IReadOnlyList<string>? UnrevertedTargetLinks = null,
    IReadOnlyList<string>? UnrevertedTargetSubjects = null);
