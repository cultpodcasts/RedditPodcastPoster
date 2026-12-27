using RedditPodcastPoster.Models.Cosmos;

namespace RedditPodcastPoster.Persistence.Abstractions.FileKeys;

/// <summary>
/// Read-only view of every <c>FileKeyClaims</c> row for the CosmosDbDownloader backup (#1765). Kept apart from
/// <see cref="IFileKeyClaimStore"/> so the claim protocol stays write-focused and its fakes do not grow.
/// </summary>
public interface IFileKeyClaimBackupReader
{
    Task<int> Count(CancellationToken cancellationToken = default);

    /// <summary>All rows: committed permanent claims (ttl -1) and any uncommitted leases that have not yet expired.</summary>
    IAsyncEnumerable<FileKeyClaim> GetAll(CancellationToken cancellationToken = default);
}
