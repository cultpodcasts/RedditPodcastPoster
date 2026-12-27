using System.Text.Json;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.Episodes.TestSupport.Fakes;

/// <summary>
/// In-memory <c>DiscoveryIdentityHolds</c>: one document per discovery result, stored as a serialised copy (like
/// Cosmos) so a caller mutating its own instance never changes what a reader sees until it saves.
/// </summary>
public sealed class InMemoryDiscoveryIdentityHoldStore : IDiscoveryIdentityHoldStore
{
    private readonly Dictionary<Guid, string> _documents = new();

    /// <summary>Every state written, in order, for assertions about when a hold is closed.</summary>
    public List<(Guid Id, DiscoveryIdentityHoldState State)> SaveLog { get; } = [];

    public Task<DiscoveryIdentityHold?> Get(Guid discoveryResultId, CancellationToken cancellationToken = default)
    {
        lock (_documents)
        {
            return Task.FromResult(
                _documents.TryGetValue(discoveryResultId, out var json)
                    ? JsonSerializer.Deserialize<DiscoveryIdentityHold>(json)
                    : null);
        }
    }

    public Task<IReadOnlyList<DiscoveryIdentityHold>> ListOpen(CancellationToken cancellationToken = default)
    {
        lock (_documents)
        {
            IReadOnlyList<DiscoveryIdentityHold> open = _documents.Values
                .Select(x => JsonSerializer.Deserialize<DiscoveryIdentityHold>(x)!)
                .Where(x => x.State == DiscoveryIdentityHoldState.Open)
                .OrderBy(x => x.CreatedUtc)
                .ToArray();
            return Task.FromResult(open);
        }
    }

    public Task Save(DiscoveryIdentityHold hold, CancellationToken cancellationToken = default)
    {
        lock (_documents)
        {
            hold.TimeToLiveSeconds = DiscoveryIdentityHold.TimeToLiveFor(hold.State);
            _documents[hold.Id] = JsonSerializer.Serialize(hold);
            SaveLog.Add((hold.Id, hold.State));
        }

        return Task.CompletedTask;
    }
}
