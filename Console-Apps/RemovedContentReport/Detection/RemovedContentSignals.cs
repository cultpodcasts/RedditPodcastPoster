namespace RemovedContentReport.Detection;

/// <summary>What <c>videos.list</c> (part <c>status</c>) said about one YouTube upload.</summary>
public enum YouTubeUploadState
{
    /// <summary>Returned, public or unlisted and not deleted / rejected: still playable.</summary>
    Available,

    /// <summary>Returned with <c>privacyStatus=private</c> (seen only with owner credentials).</summary>
    Private,

    /// <summary>Returned with <c>uploadStatus=deleted</c>.</summary>
    Deleted,

    /// <summary>Returned with <c>uploadStatus=rejected</c> or <c>failed</c>; the detail carries the reason.</summary>
    Rejected,

    /// <summary>
    /// Asked for but absent from the response. With an API key the API gives no reason: the video is deleted,
    /// private, or its channel was terminated.
    /// </summary>
    NotReturned,

    /// <summary>Not asked for (quota budget reached).</summary>
    NotChecked,

    /// <summary>The call failed or quota ran out: says nothing about the video.</summary>
    Error
}

/// <summary>Existence of the episode's id on a service the report does not read through YouTube.</summary>
public enum ServiceState
{
    /// <summary>The episode holds no id for the service.</summary>
    NoId,

    /// <summary>The episode holds an id but nothing looked it up.</summary>
    NotChecked,

    /// <summary>The lookup found the item.</summary>
    Present,

    /// <summary>The lookup said the item does not exist (a definite not-found, not an error or a rate limit).</summary>
    Missing,

    /// <summary>The lookup errored, timed out or was rate limited.</summary>
    Error
}

/// <summary>Whether the stored YouTube thumbnail still serves a real image. A weak signal.</summary>
public enum ThumbnailState
{
    NoImage,
    NotChecked,
    Usable,
    Unusable,
    Error
}

public enum RemovalVerdict
{
    /// <summary>At least one held service still has the item.</summary>
    Available,

    /// <summary>Every service the episode holds says it is gone. A candidate for a curator, never an action.</summary>
    LikelyRemoved,

    /// <summary>One service says it is gone and the rest were not checked.</summary>
    PartiallyUnavailable,

    /// <summary>Not enough evidence, or a check failed.</summary>
    Unknown
}

public enum RemovalConfidence
{
    None,
    Low,
    Medium,
    High
}

public enum EvidenceStrength
{
    Strong,
    Weak,
    Info
}

public sealed record YouTubeUploadSignal(string VideoId, YouTubeUploadState State, string? Detail = null);

/// <summary>Every signal gathered for one episode; the assessor's only per-episode input.</summary>
public sealed record EpisodeSignals(
    Guid EpisodeId,
    string Title,
    DateTime ReleasedUtc,
    IReadOnlyList<YouTubeUploadSignal> YouTube,
    ServiceState Spotify,
    ServiceState Apple,
    ThumbnailState Thumbnail,
    IReadOnlyList<string>? OtherServices = null);

public sealed record Evidence(EvidenceStrength Strength, string Signal, string Detail);

public sealed record EpisodeAssessment(
    EpisodeSignals Signals,
    RemovalVerdict Verdict,
    RemovalConfidence Confidence,
    IReadOnlyList<Evidence> Evidence);

/// <summary>Thresholds for the parent-level pattern.</summary>
/// <param name="MinConclusiveEpisodes">Fewer conclusive episodes than this is never called a purge.</param>
/// <param name="PurgeShare">A purge needs MORE than this share of the conclusive episodes LikelyRemoved (gone from every held service).</param>
public sealed record SeriesPatternThresholds(int MinConclusiveEpisodes = 5, double PurgeShare = 0.5);

public sealed record SeriesAssessment(
    IReadOnlyList<EpisodeAssessment> Episodes,
    int Available,
    int LikelyRemoved,
    int PartiallyUnavailable,
    int Unknown,
    bool IsPublisherPurge,
    bool IsInconclusive)
{
    public int Total => Episodes.Count;

    /// <summary>Episodes with a verdict other than <see cref="RemovalVerdict.Unknown"/>.</summary>
    public int Conclusive => Available + LikelyRemoved + PartiallyUnavailable;

    /// <summary>YouTube-side only: LikelyRemoved plus PartiallyUnavailable over the conclusive episodes (0 when none).</summary>
    public double YouTubeGoneShare =>
        Conclusive == 0 ? 0 : (double)(LikelyRemoved + PartiallyUnavailable) / Conclusive;

    /// <summary>LikelyRemoved (gone from every held service) over the conclusive episodes (0 when none).</summary>
    public double RemovedShare => Conclusive == 0 ? 0 : (double)LikelyRemoved / Conclusive;
}
