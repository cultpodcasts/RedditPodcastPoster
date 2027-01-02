using RedditPodcastPoster.Models.Catalogue;

namespace RedditPodcastPoster.Persistence.Abstractions.Repositories;

/// <summary>
/// Latest kind-transfer job state per source podcast (dedicated <c>ParentKindTransferJobs</c> container). Complements the single-flight
/// <see cref="IParentKindTransferLockStore"/> marker used while a transfer is executing. A job expires by Cosmos TTL
/// a week after its last write, so <see cref="Get"/> may return null and callers must treat that as "no job".
/// </summary>
public interface IParentKindTransferJobStore
{
    Task<ParentKindTransferJob?> Get(Guid podcastId);

    Task Save(ParentKindTransferJob job);

    /// <summary>Every unexpired job moving to <paramref name="targetKind"/>, finished or not.</summary>
    IAsyncEnumerable<ParentKindTransferJob> GetByTargetKind(CatalogueParentKind targetKind);
}
