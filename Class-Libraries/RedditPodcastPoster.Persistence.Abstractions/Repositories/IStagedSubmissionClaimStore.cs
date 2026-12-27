namespace RedditPodcastPoster.Persistence.Abstractions.Repositories;

/// <summary>
/// Atomic per-URL claims for staging (#1698). A claim is one item in the dedicated <c>StagedSubmissionClaims</c>
/// container (id = hash of the normalised URL, partition = id), created with a conditional create; a 409 means
/// another staging call holds the link. Claims are short leases (per-item ttl) and are never read for state.
/// </summary>
public interface IStagedSubmissionClaimStore
{
    /// <summary>
    /// Claims every URL for <paramref name="stagedId"/>. True when all were created (or already held by the same id);
    /// when one is held by another id, any claim this call made is released and false is returned. If a claim fails for
    /// any other reason the claims made so far are released (best effort) before the exception is rethrown.
    /// </summary>
    Task<bool> TryClaim(
        IReadOnlyCollection<string> normalisedUrls, Guid stagedId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Releases the claims this id holds. Best effort: a failure to release is logged and never thrown, because a
    /// claim is only a short lease that expires on its own.
    /// </summary>
    Task Release(
        IReadOnlyCollection<string> normalisedUrls, Guid stagedId, CancellationToken cancellationToken = default);
}
