using RedditPodcastPoster.Models.Search;

namespace RedditPodcastPoster.Persistence.Abstractions.Repositories;

/// <summary>Reads, saves and deletes the <see cref="D1SearchPushRetry"/> items (#1709), one per failed D1 push.</summary>
public interface ID1SearchPushRetryStore
{
    /// <param name="operation">The operation name, <c>Upsert</c> or <c>Delete</c>.</param>
    /// <returns>The queued push, or null when none is queued for that operation and document.</returns>
    Task<D1SearchPushRetry?> GetAsync(string operation, string documentId, CancellationToken cancellationToken = default);

    Task SaveAsync(D1SearchPushRetry record, CancellationToken cancellationToken = default);

    /// <summary>Removes the queued push. A missing item is not an error.</summary>
    Task DeleteAsync(string operation, string documentId, CancellationToken cancellationToken = default);

    /// <summary>Every queued push, pending and abandoned. The set is small (only failed pushes), so it is read whole.</summary>
    Task<IReadOnlyList<D1SearchPushRetry>> ListAsync(CancellationToken cancellationToken = default);
}
