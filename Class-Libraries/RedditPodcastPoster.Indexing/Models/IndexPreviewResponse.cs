namespace RedditPodcastPoster.Indexing.Models;

/// <summary>
/// Outcome of <c>IIndexer.Preview</c>, a dry-run index that saves nothing to the catalogue (a backlog preview keeps a
/// 30-minute preview hand-off in LookUps). The counts are set only when <see cref="IndexStatus"/> is
/// <see cref="Models.IndexStatus.Performed"/>.
/// </summary>
/// <param name="HandoffExpiresUtc">
/// When the episodes this preview found stop being available to the confirm (cultpodcasts/RedditPodcastPoster#1656).
/// Null when none were kept (the confirm then discovers for itself).
/// </param>
public record IndexPreviewResponse(
    IndexStatus IndexStatus,
    int NewEpisodeCount = 0,
    int IgnoredEpisodeCount = 0,
    DateTime? HandoffExpiresUtc = null);
