using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.Episodes.TestSupport.Fakes;

/// <summary>
/// In-memory preview hand-off with the same replace-per-podcast, attempt-id delete scoping and expiry rules as the
/// <c>IndexPreviewHandoffs</c> Cosmos store (<see cref="IndexPreviewHandoff.LifetimeSeconds"/>).
/// </summary>
public sealed class InMemoryIndexPreviewHandoffStore : IIndexPreviewHandoffStore
{
    private readonly Dictionary<Guid, IndexPreviewHandoffSnapshot> _handoffs = new();

    /// <summary>When set, <see cref="Save"/> throws it (a Cosmos store failure).</summary>
    public Exception? SaveError { get; set; }

    /// <summary>When set, <see cref="TryGet"/> throws it (a Cosmos store failure).</summary>
    public Exception? GetError { get; set; }

    /// <summary>Optional async hook invoked on <see cref="Save"/> (e.g. to simulate a stalled Cosmos write).</summary>
    public Func<CancellationToken, Task>? OnSave { get; set; }

    /// <summary>Optional async hook invoked on <see cref="TryGet"/> (e.g. to simulate a stalled Cosmos read).</summary>
    public Func<CancellationToken, Task>? OnTryGet { get; set; }

    /// <summary>Optional async hook invoked on <see cref="Delete"/> (e.g. to simulate a stalled Cosmos delete).</summary>
    public Func<CancellationToken, Task>? OnDelete { get; set; }

    /// <summary>Number of <see cref="Delete"/> calls.</summary>
    public int Deletes { get; private set; }

    public bool Contains(Guid podcastId)
    {
        lock (_handoffs)
        {
            return _handoffs.ContainsKey(podcastId);
        }
    }

    public async Task<DateTime> Save(
        Guid podcastId,
        IReadOnlyList<Episode> episodes,
        int newEpisodeCount,
        int ignoredEpisodeCount,
        DateTime nowUtc,
        CancellationToken cancellationToken = default)
    {
        if (OnSave != null)
        {
            await OnSave(cancellationToken);
        }

        if (SaveError != null)
        {
            throw SaveError;
        }

        var expiresUtc = nowUtc.AddSeconds(IndexPreviewHandoff.LifetimeSeconds);
        lock (_handoffs)
        {
            _handoffs[podcastId] = new IndexPreviewHandoffSnapshot(
                podcastId,
                Guid.NewGuid(),
                nowUtc,
                expiresUtc,
                newEpisodeCount,
                ignoredEpisodeCount,
                episodes.ToList());
        }

        return expiresUtc;
    }

    public async Task<IndexPreviewHandoffSnapshot?> TryGet(
        Guid podcastId,
        DateTime nowUtc,
        CancellationToken cancellationToken = default)
    {
        if (OnTryGet != null)
        {
            await OnTryGet(cancellationToken);
        }

        if (GetError != null)
        {
            throw GetError;
        }

        lock (_handoffs)
        {
            return _handoffs.TryGetValue(podcastId, out var handoff) && handoff.ExpiresUtc > nowUtc ? handoff : null;
        }
    }

    public Task<IndexPreviewHandoffHeader?> Peek(
        Guid podcastId,
        DateTime nowUtc,
        CancellationToken cancellationToken = default)
    {
        lock (_handoffs)
        {
            return Task.FromResult(
                _handoffs.TryGetValue(podcastId, out var handoff) && handoff.ExpiresUtc > nowUtc
                    ? new IndexPreviewHandoffHeader(
                        podcastId,
                        handoff.AttemptId,
                        handoff.CreatedUtc,
                        handoff.ExpiresUtc,
                        handoff.NewEpisodeCount,
                        handoff.IgnoredEpisodeCount,
                        handoff.Episodes.Count)
                    : null);
        }
    }

    public Task<DateTime?> Retain(
        Guid podcastId,
        Guid expectedAttemptId,
        DateTime nowUtc,
        TimeSpan lifetime,
        CancellationToken cancellationToken = default)
    {
        lock (_handoffs)
        {
            if (!_handoffs.TryGetValue(podcastId, out var existing) ||
                existing.AttemptId != expectedAttemptId ||
                existing.ExpiresUtc <= nowUtc)
            {
                return Task.FromResult<DateTime?>(null);
            }

            var expiresUtc = nowUtc.Add(lifetime);
            if (expiresUtc > existing.ExpiresUtc)
            {
                _handoffs[podcastId] = existing with { ExpiresUtc = expiresUtc };
            }

            return Task.FromResult<DateTime?>(_handoffs[podcastId].ExpiresUtc);
        }
    }

    public async Task Delete(
        Guid podcastId,
        Guid expectedAttemptId,
        CancellationToken cancellationToken = default)
    {
        if (OnDelete != null)
        {
            await OnDelete(cancellationToken);
        }

        lock (_handoffs)
        {
            Deletes++;
            if (_handoffs.TryGetValue(podcastId, out var existing) && existing.AttemptId == expectedAttemptId)
            {
                _handoffs.Remove(podcastId);
            }
        }
    }
}
