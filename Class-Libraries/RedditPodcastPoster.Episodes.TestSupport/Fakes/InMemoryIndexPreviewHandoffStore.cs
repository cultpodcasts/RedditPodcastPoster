using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.Episodes.TestSupport.Fakes;

/// <summary>
/// In-memory preview hand-off with the same replace-per-podcast and expiry rules as the LookUps store
/// (<see cref="IndexPreviewHandoff.LifetimeSeconds"/>).
/// </summary>
public sealed class InMemoryIndexPreviewHandoffStore : IIndexPreviewHandoffStore
{
    private readonly Dictionary<Guid, IndexPreviewHandoffSnapshot> _handoffs = new();

    /// <summary>When set, <see cref="Save"/> throws it (a LookUps failure).</summary>
    public Exception? SaveError { get; set; }

    /// <summary>When set, <see cref="TryGet"/> throws it (a LookUps failure).</summary>
    public Exception? GetError { get; set; }

    /// <summary>Number of <see cref="Delete"/> calls.</summary>
    public int Deletes { get; private set; }

    public bool Contains(Guid podcastId)
    {
        lock (_handoffs)
        {
            return _handoffs.ContainsKey(podcastId);
        }
    }

    public Task<DateTime> Save(
        Guid podcastId,
        IReadOnlyList<Episode> episodes,
        int newEpisodeCount,
        int ignoredEpisodeCount,
        DateTime nowUtc,
        CancellationToken cancellationToken = default)
    {
        if (SaveError != null)
        {
            throw SaveError;
        }

        var expiresUtc = nowUtc.AddSeconds(IndexPreviewHandoff.LifetimeSeconds);
        lock (_handoffs)
        {
            _handoffs[podcastId] = new IndexPreviewHandoffSnapshot(
                podcastId, nowUtc, expiresUtc, newEpisodeCount, ignoredEpisodeCount, episodes.ToList());
        }

        return Task.FromResult(expiresUtc);
    }

    public Task<IndexPreviewHandoffSnapshot?> TryGet(
        Guid podcastId,
        DateTime nowUtc,
        CancellationToken cancellationToken = default)
    {
        if (GetError != null)
        {
            throw GetError;
        }

        lock (_handoffs)
        {
            return Task.FromResult(
                _handoffs.TryGetValue(podcastId, out var handoff) && handoff.ExpiresUtc > nowUtc ? handoff : null);
        }
    }

    public Task Delete(Guid podcastId, CancellationToken cancellationToken = default)
    {
        lock (_handoffs)
        {
            Deletes++;
            _handoffs.Remove(podcastId);
        }

        return Task.CompletedTask;
    }
}
