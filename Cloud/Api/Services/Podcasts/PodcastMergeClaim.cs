using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace Api.Services.Podcasts;

/// <summary>
/// The merge markers of both podcasts (#1921), taken lowest id first so two merges of the same pair cannot each hold
/// one. A kind transfer refuses a podcast with a fresh marker, and a merge refuses one a kind transfer holds: each
/// takes its own marker before looking for the other's.
/// </summary>
public sealed class PodcastMergeClaim
{
    public static readonly TimeSpan StaleAfter = PodcastKindTransferService.LockStaleAfter;

    private readonly IParentMergeLockStore _store;
    private readonly ParentMergeLockHandle[] _handles;

    private PodcastMergeClaim(IParentMergeLockStore store, ParentMergeLockHandle[] handles)
    {
        _store = store;
        _handles = handles;
    }

    /// <returns>Null when another merge holds either podcast.</returns>
    public static async Task<PodcastMergeClaim?> TryTake(
        IParentMergeLockStore store, Guid targetId, Guid sourceId, Guid mergeId, DateTime nowUtc)
    {
        var taken = new List<ParentMergeLockHandle>();
        foreach (var podcastId in new[] {targetId, sourceId}.Order())
        {
            var handle = await store.TryAcquire(podcastId, mergeId, nowUtc, StaleAfter);
            if (handle is null)
            {
                await new PodcastMergeClaim(store, taken.ToArray()).Release();
                return null;
            }

            taken.Add(handle);
        }

        return new PodcastMergeClaim(store, taken.ToArray());
    }

    public static async Task<bool> IsHeld(IParentMergeLockStore store, Guid podcastId, DateTime nowUtc) =>
        await store.TryGet(podcastId) is { } marker && nowUtc - marker.HeartbeatUtc < StaleAfter;

    /// <returns>False when a marker was lost; the holder must stop writing.</returns>
    public async Task<bool> Renew(DateTime nowUtc)
    {
        for (var i = 0; i < _handles.Length; i++)
        {
            var renewed = await _store.Renew(_handles[i], nowUtc, StaleAfter);
            if (renewed is null)
            {
                return false;
            }

            _handles[i] = renewed;
        }

        return true;
    }

    public async Task Release()
    {
        foreach (var handle in _handles)
        {
            await _store.Release(handle);
        }
    }
}
