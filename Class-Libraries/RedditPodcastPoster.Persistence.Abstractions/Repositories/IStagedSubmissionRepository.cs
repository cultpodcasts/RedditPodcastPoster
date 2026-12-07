using RedditPodcastPoster.Models.StagedSubmissions;

namespace RedditPodcastPoster.Persistence.Abstractions.Repositories;

/// <summary>
/// Staged submits in the dedicated <c>StagedSubmissions</c> container (#1211; partition <c>/id</c>). Every write
/// stamps <see cref="StagedSubmission.UpdatedAt"/> and recomputes the per-item ttl and
/// <see cref="StagedSubmission.ExpiresAt"/> from the item's state, so no writer can persist an item that never expires.
/// Cosmos TTL deletes expired items, so readers treat a missing item as gone, not as an error.
/// </summary>
public interface IStagedSubmissionRepository : IRepository<StagedSubmission>
{
    /// <returns>The item, or null when it never existed or Cosmos TTL has purged it.</returns>
    Task<StagedSubmission?> GetById(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the item only if its stored ETag still equals <paramref name="etag"/>.
    /// Returns the new ETag, or <c>null</c> when the item changed concurrently or is gone.
    /// </summary>
    Task<string?> TryReplace(StagedSubmission submission, string etag, CancellationToken cancellationToken = default);

    /// <summary>Active (Staged, AwaitingSupervisorReview or Committing) items whose normalised URLs include <paramref name="normalisedUrl"/>.</summary>
    IAsyncEnumerable<StagedSubmission> GetActiveByNormalisedUrl(
        string normalisedUrl, CancellationToken cancellationToken = default);

    IAsyncEnumerable<StagedSubmission> GetByState(
        StagedSubmissionState state, CancellationToken cancellationToken = default);

    IAsyncEnumerable<StagedSubmission> GetBySubmitter(
        string submitterSubject, CancellationToken cancellationToken = default);
}
