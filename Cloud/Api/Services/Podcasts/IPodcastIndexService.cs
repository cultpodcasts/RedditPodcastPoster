using Api.Models;

namespace Api.Services.Podcasts;

public interface IPodcastIndexService
{
    /// <summary>Curator hub Index: keep <c>ReleasedSince</c> from <c>indexer__ReleasedDaysAgo</c>.</summary>
    Task<PodcastIndexResult> IndexAsync(string podcastName, CancellationToken cancellationToken);

    /// <summary>
    /// Curator cold-start / backlog Index: use the far-past <c>ReleasedSince</c> floor so providers walk essentially the full catalogue.
    /// When <paramref name="requirePreview"/> is true, an expired or missing preview hand-off returns
    /// <see cref="PodcastIndexStatus.PreviewExpired"/> instead of running the slow full catalogue walk (#1656).
    /// </summary>
    Task<PodcastIndexResult> IndexBacklogAsync(
        string podcastName,
        CancellationToken cancellationToken,
        bool requirePreview = false);

    /// <summary>
    /// Read-only dry run of <see cref="IndexBacklogAsync"/>: counts the episodes a backlog Index would add, with the same
    /// indexing context. Saves nothing and does not touch the search index.
    /// </summary>
    Task<PodcastIndexPreviewResult> PreviewBacklogAsync(string podcastName, CancellationToken cancellationToken);
}
