using RedditPodcastPoster.Models.Catalogue;

namespace RedditPodcastPoster.Persistence.Abstractions.Repositories;

/// <summary>
/// Latest backlog-confirm job per podcast (dedicated <c>BacklogConfirmJobs</c> container, #1668). A job expires by
/// Cosmos TTL a week after its last write, so <see cref="Get"/> may return null and callers must treat that as "no job".
/// </summary>
public interface IBacklogConfirmJobStore
{
    Task<BacklogConfirmJob?> Get(Guid podcastId, CancellationToken cancellationToken = default);

    /// <summary>Upserts the job under its deterministic id and re-asserts the 7-day ttl.</summary>
    Task Save(BacklogConfirmJob job, CancellationToken cancellationToken = default);
}
