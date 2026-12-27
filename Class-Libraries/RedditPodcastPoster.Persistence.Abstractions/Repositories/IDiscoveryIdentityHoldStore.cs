using RedditPodcastPoster.Models.Discovery;

namespace RedditPodcastPoster.Persistence.Abstractions.Repositories;

/// <summary>
/// Discovery identity holds (dedicated <c>DiscoveryIdentityHolds</c> container, #1703), keyed by discovery result id.
/// A hold expires by Cosmos TTL, so <see cref="Get"/> may return null and callers must treat that as "no hold".
/// </summary>
public interface IDiscoveryIdentityHoldStore
{
    Task<DiscoveryIdentityHold?> Get(Guid discoveryResultId, CancellationToken cancellationToken = default);

    /// <summary>Every <see cref="DiscoveryIdentityHoldState.Open"/> hold, oldest first.</summary>
    Task<IReadOnlyList<DiscoveryIdentityHold>> ListOpen(CancellationToken cancellationToken = default);

    /// <summary>Upserts the hold under its id and sets the ttl from its state (Open 30 days, finished 7 days).</summary>
    Task Save(DiscoveryIdentityHold hold, CancellationToken cancellationToken = default);
}
