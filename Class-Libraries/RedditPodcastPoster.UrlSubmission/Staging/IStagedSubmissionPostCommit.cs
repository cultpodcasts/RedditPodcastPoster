using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.UrlSubmission.Models;

namespace RedditPodcastPoster.UrlSubmission.Staging;

/// <summary>What a committed item needs for its best-effort index and hero steps (#1684 step 4).</summary>
public sealed record StagedCommittedItem(
    ContentKind Kind,
    StagedSubmissionParentKind? ParentKind,
    Guid? ParentId,
    Guid ChildId);

/// <summary>
/// Which best-effort steps ran. <c>Indexed</c> is true when the search document was uploaded. <c>HeroChecked</c> is true
/// when the hero auto-promote rule was evaluated (the rule itself decides whether the item is promoted). A step that did
/// not run is false; neither flag changes the commit outcome.
/// </summary>
public sealed record StagedPostCommitResult(bool Indexed, bool HeroChecked);

/// <summary>
/// Runs the search index and hero auto-promote for a committed item, best effort (S7, #1684 step 4). Called after the
/// catalogue write and before the <c>Committed</c> state is stored. Implementations log and return; they do not throw
/// for a failed upload or promote.
/// </summary>
public interface IStagedSubmissionPostCommit
{
    Task<StagedPostCommitResult> RunAsync(StagedCommittedItem item, CancellationToken cancellationToken = default);
}

/// <summary>
/// Uploads a committed item's search document. The host implements it: the search upload (IPlayableSearchDocumentSwap)
/// lives in the EntitySearchIndexer, which this library does not reference. Returns false when the upload failed.
/// </summary>
public interface IStagedSubmissionSearchUploader
{
    Task<bool> UploadEpisodeAsync(CatalogueSearchSource source, CancellationToken cancellationToken = default);

    Task<bool> UploadFilmAsync(Film film, CancellationToken cancellationToken = default);
}
