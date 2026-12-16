using Api.Models;

namespace Api.Services.Podcasts;

public interface IPodcastIndexService
{
    /// <summary>Curator hub Index: keep <c>ReleasedSince</c> from <c>indexer__ReleasedDaysAgo</c>.</summary>
    Task<PodcastIndexResult> IndexAsync(string podcastName, CancellationToken cancellationToken);

    /// <summary>
    /// Read-only dry run of the backlog confirm: counts the episodes a backlog Index would add, with the same
    /// indexing context. Saves nothing and does not touch the search index.
    /// </summary>
    Task<PodcastIndexPreviewResult> PreviewBacklogAsync(string podcastName, CancellationToken cancellationToken);
}
