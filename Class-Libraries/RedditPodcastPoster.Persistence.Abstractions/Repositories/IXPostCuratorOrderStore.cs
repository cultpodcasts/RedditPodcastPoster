using RedditPodcastPoster.Models.Social;

namespace RedditPodcastPoster.Persistence.Abstractions.Repositories;

/// <summary>The persisted curator order for X posting (#1990). Inert until the ranker is given it.</summary>
public interface IXPostCuratorOrderStore
{
    /// <summary>The stored order, or null when none has been written.</summary>
    Task<XPostCuratorOrder?> Get(CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the whole order with <paramref name="items"/> (ranks are assigned from list position) and stamps
    /// <paramref name="updatedUtc"/>. Idempotent: the same list always yields the same stored items.
    /// </summary>
    Task Replace(IReadOnlyList<XPostCuratorOrderItem> items, DateTime updatedUtc,
        CancellationToken cancellationToken = default);
}
