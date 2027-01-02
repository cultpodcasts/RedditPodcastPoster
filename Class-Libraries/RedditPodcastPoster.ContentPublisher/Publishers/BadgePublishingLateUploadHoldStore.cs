using RedditPodcastPoster.Models.LateUploads;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.ContentPublisher.Publishers;

/// <summary>Republishes the late-upload badge data after every write (#2308).</summary>
public class BadgePublishingLateUploadHoldStore(
    ILateUploadHoldStore inner,
    IDiscoveryBadgePublisher publisher) : ILateUploadHoldStore
{
    public Task<LateUploadHold?> Get(Guid holdId, CancellationToken cancellationToken = default) =>
        inner.Get(holdId, cancellationToken);

    public Task<IReadOnlyList<LateUploadHold>> ListUndecided(CancellationToken cancellationToken = default) =>
        inner.ListUndecided(cancellationToken);

    public async Task Save(LateUploadHold hold, CancellationToken cancellationToken = default)
    {
        await inner.Save(hold, cancellationToken);
        await publisher.PublishLateUploads(inner);
    }

    public async Task<bool> TryReplace(LateUploadHold hold, CancellationToken cancellationToken = default)
    {
        var replaced = await inner.TryReplace(hold, cancellationToken);
        if (replaced)
        {
            await publisher.PublishLateUploads(inner);
        }

        return replaced;
    }

    public Task<int> Count() => inner.Count();

    public IAsyncEnumerable<LateUploadHold> GetAll() => inner.GetAll();
}
