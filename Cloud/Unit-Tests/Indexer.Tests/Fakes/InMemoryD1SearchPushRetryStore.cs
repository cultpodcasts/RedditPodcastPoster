using RedditPodcastPoster.Models.Search;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace Indexer.Tests.Fakes;

/// <summary>An in-memory D1 push-retry queue with the store's semantics: one item per (operation, document id).</summary>
public sealed class InMemoryD1SearchPushRetryStore : ID1SearchPushRetryStore
{
    private readonly Dictionary<Guid, D1SearchPushRetry> _items = [];

    public IEnumerable<D1SearchPushRetry> Items => _items.Values;

    /// <summary>The only queued item. Throws when the queue does not hold exactly one.</summary>
    public D1SearchPushRetry Single() => _items.Values.Single();

    public void Seed(D1SearchPushRetry record)
    {
        record.Id = D1SearchPushRetry.CreateId(record.Operation, record.DocumentId);
        _items[record.Id] = record;
    }

    public Task<D1SearchPushRetry?> GetAsync(string operation, string documentId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_items.TryGetValue(D1SearchPushRetry.CreateId(operation, documentId), out var record) ? record : null);

    public Task SaveAsync(D1SearchPushRetry record, CancellationToken cancellationToken = default)
    {
        _items[D1SearchPushRetry.CreateId(record.Operation, record.DocumentId)] = record;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string operation, string documentId, CancellationToken cancellationToken = default)
    {
        _items.Remove(D1SearchPushRetry.CreateId(operation, documentId));
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<D1SearchPushRetry>> ListAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<D1SearchPushRetry>>(_items.Values.ToList());
}
