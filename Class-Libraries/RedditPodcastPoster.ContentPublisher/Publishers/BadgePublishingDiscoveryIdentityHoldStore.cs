using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.ContentPublisher.Publishers;

/// <summary>Republishes the identity-hold badge data after every write (#2261).</summary>
public class BadgePublishingDiscoveryIdentityHoldStore(
    IDiscoveryIdentityHoldStore inner,
    IDiscoveryBadgePublisher publisher) : IDiscoveryIdentityHoldStore
{
    public Task<DiscoveryIdentityHold?> Get(Guid discoveryResultId, CancellationToken cancellationToken = default) =>
        inner.Get(discoveryResultId, cancellationToken);

    public Task<IReadOnlyList<DiscoveryIdentityHold>> ListOpen(CancellationToken cancellationToken = default) =>
        inner.ListOpen(cancellationToken);

    public async Task Save(DiscoveryIdentityHold hold, CancellationToken cancellationToken = default)
    {
        await inner.Save(hold, cancellationToken);
        await publisher.PublishIdentityHolds(inner);
    }
}
