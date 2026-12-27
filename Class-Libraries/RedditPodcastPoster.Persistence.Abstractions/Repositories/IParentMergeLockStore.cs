using RedditPodcastPoster.Models.Catalogue;

namespace RedditPodcastPoster.Persistence.Abstractions.Repositories;

/// <summary>One merge marker per podcast in LookUps (#1921). Every write is etag-checked.</summary>
public interface IParentMergeLockStore
{
    /// <summary>
    /// Takes the marker of <paramref name="parentId"/> for <paramref name="mergeId"/>. Refused (null) while another
    /// merge holds a fresh marker. A stale marker, or one of the same merge (the claim the command made, or a worker
    /// that has gone), is taken over.
    /// </summary>
    Task<ParentMergeLockHandle?> TryAcquire(Guid parentId, Guid mergeId, DateTime nowUtc, TimeSpan staleAfter);

    /// <returns>The new handle, or null when the marker was taken over or removed.</returns>
    Task<ParentMergeLockHandle?> Renew(ParentMergeLockHandle handle, DateTime nowUtc, TimeSpan staleAfter);

    /// <summary>Removes the marker if this handle still holds it. Never throws for a lost or missing marker.</summary>
    Task Release(ParentMergeLockHandle handle);

    Task<ParentMergeLock?> TryGet(Guid parentId);
}

public sealed record ParentMergeLockHandle(Guid ParentId, Guid MergeId, Guid AttemptId, string? ETag);
