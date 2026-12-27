using RedditPodcastPoster.Models.StagedSubmissions;

namespace RedditPodcastPoster.UrlSubmission.Staging;

public enum PromotePreviewOutcome
{
    /// <summary>A promote would stage a new item for review.</summary>
    NewItem = 0,

    /// <summary>The catalogue already stores the link: a promote stages nothing.</summary>
    AlreadyInCatalogue,

    /// <summary>An active staged item already holds the link.</summary>
    AlreadyAwaitingReview,

    /// <summary>A promote would refuse the link.</summary>
    Rejected,

    /// <summary>The link could not be looked at, so what a promote would do is not known.</summary>
    Unknown
}

/// <param name="Readable">False when the link's details could not be read; <paramref name="Message"/> says so.</param>
/// <param name="Publisher">The podcast, show, channel or publisher name.</param>
/// <param name="Existing">The stored item that holds, or would be matched by, the link.</param>
/// <param name="SubmitWouldAddLink">A direct submit (not a promote) would add this link to <paramref name="Existing"/>.</param>
/// <param name="Parent">Where a new item would be filed.</param>
/// <param name="NeedsAnswers">Questions the curator is asked when the staged item is committed: language, identity.</param>
/// <param name="Failure">The error behind an unreadable link, for the host to log. Never shown.</param>
public sealed record PromotePreview(
    PromotePreviewOutcome Outcome,
    bool Readable,
    string? Title = null,
    string? Publisher = null,
    Uri? Thumbnail = null,
    string? ContentKind = null,
    PromotePreviewItem? Existing = null,
    bool SubmitWouldAddLink = false,
    StagedSubmissionParent? Parent = null,
    Guid? StagedSubmissionId = null,
    IReadOnlyList<string>? NeedsAnswers = null,
    string? Message = null,
    Exception? Failure = null);

public sealed record PromotePreviewItem(Guid? Id, string? Title, string? ParentName);
