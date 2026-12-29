using System.Text.Json;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.Episodes.TestSupport.Fakes;

/// <summary>Merge markers with the same fresh / stale / same-merge rules as the LookUps store.</summary>
public sealed class InMemoryParentMergeLockStore : IParentMergeLockStore
{
    private readonly Dictionary<Guid, ParentMergeLock> _markers = new();

    /// <summary>Parent ids in the order their markers were taken.</summary>
    public List<Guid> Acquisitions { get; } = [];

    public bool IsHeld(Guid parentId) => _markers.ContainsKey(parentId);

    /// <summary>Another merge takes the marker, so the current holder's next renewal finds it lost.</summary>
    public void Steal(Guid parentId, Guid mergeId, DateTime nowUtc) =>
        _markers[parentId] = new ParentMergeLock
            {ParentId = parentId, MergeId = mergeId, AttemptId = Guid.NewGuid(), HeartbeatUtc = nowUtc};

    public Task<ParentMergeLockHandle?> TryAcquire(Guid parentId, Guid mergeId, DateTime nowUtc, TimeSpan staleAfter)
    {
        if (_markers.TryGetValue(parentId, out var held) && held.MergeId != mergeId &&
            nowUtc - held.HeartbeatUtc < staleAfter)
        {
            return Task.FromResult<ParentMergeLockHandle?>(null);
        }

        var attemptId = Guid.NewGuid();
        _markers[parentId] = new ParentMergeLock
            {ParentId = parentId, MergeId = mergeId, AttemptId = attemptId, HeartbeatUtc = nowUtc};
        Acquisitions.Add(parentId);
        return Task.FromResult<ParentMergeLockHandle?>(
            new ParentMergeLockHandle(parentId, mergeId, attemptId, attemptId.ToString()));
    }

    public Task<ParentMergeLockHandle?> Renew(ParentMergeLockHandle handle, DateTime nowUtc, TimeSpan staleAfter)
    {
        if (!_markers.TryGetValue(handle.ParentId, out var held) || held.AttemptId != handle.AttemptId)
        {
            return Task.FromResult<ParentMergeLockHandle?>(null);
        }

        held.HeartbeatUtc = nowUtc;
        return Task.FromResult<ParentMergeLockHandle?>(handle);
    }

    public Task Release(ParentMergeLockHandle handle)
    {
        if (_markers.TryGetValue(handle.ParentId, out var held) && held.AttemptId == handle.AttemptId)
        {
            _markers.Remove(handle.ParentId);
        }

        return Task.CompletedTask;
    }

    public Task<ParentMergeLock?> TryGet(Guid parentId) =>
        Task.FromResult(_markers.GetValueOrDefault(parentId));
}

public sealed class InMemoryParentMergeJobStore : IParentMergeJobStore
{
    private readonly Dictionary<Guid, string> _jobs = new();

    public Task<ParentMergeJob?> Get(Guid mergeId) =>
        Task.FromResult(_jobs.TryGetValue(mergeId, out var json)
            ? JsonSerializer.Deserialize<ParentMergeJob>(json)
            : null);

    /// <summary>The status document expires long before its backup.</summary>
    public void Expire(Guid mergeId) => _jobs.Remove(mergeId);

    public Task Save(ParentMergeJob job)
    {
        _jobs[job.Id] = JsonSerializer.Serialize(job);
        return Task.CompletedTask;
    }
}

public sealed class InMemoryParentMergeBackupStore : IParentMergeBackupStore
{
    private readonly Dictionary<(Guid MergeId, Guid ItemId), string> _rows = new();

    /// <summary>Changes or loses a saved row as it is read, to model a backup that did not read back.</summary>
    public Func<ParentMergeBackup, ParentMergeBackup?>? OnRead { get; set; }

    public Task<bool> TryCreate(ParentMergeBackup row) =>
        Task.FromResult(_rows.TryAdd((row.MergeId, row.Id), JsonSerializer.Serialize(row)));

    public Task<ParentMergeBackup?> Get(Guid mergeId, Guid itemId) =>
        Task.FromResult(_rows.TryGetValue((mergeId, itemId), out var json) ? Read(json) : null);

    public async IAsyncEnumerable<ParentMergeBackup> GetByMerge(Guid mergeId)
    {
        foreach (var row in _rows.Where(x => x.Key.MergeId == mergeId).Select(x => Read(x.Value)).ToArray())
        {
            if (row is not null)
            {
                yield return row;
            }
        }

        await Task.CompletedTask;
    }

    /// <summary>Makes recording an outcome fail for the items it matches.</summary>
    public Func<Guid, bool>? FailRecordOutcome { get; set; }

    public Task RecordOutcome(Guid mergeId, Guid itemId, ParentMergeOutcome outcome)
    {
        if (FailRecordOutcome?.Invoke(itemId) == true)
        {
            throw new InvalidOperationException("The outcome was not recorded.");
        }

        var row = JsonSerializer.Deserialize<ParentMergeBackup>(_rows[(mergeId, itemId)])!;
        row.Outcome = outcome;
        _rows[(mergeId, itemId)] = JsonSerializer.Serialize(row);
        return Task.CompletedTask;
    }

    public Task<int> Count() => Task.FromResult(_rows.Count);

    public async IAsyncEnumerable<ParentMergeBackup> GetAll()
    {
        foreach (var row in _rows.Values.Select(Read).ToArray())
        {
            if (row is not null)
            {
                yield return row;
            }
        }

        await Task.CompletedTask;
    }

    private ParentMergeBackup? Read(string json)
    {
        var row = JsonSerializer.Deserialize<ParentMergeBackup>(json)!;
        return OnRead is null ? row : OnRead(row);
    }
}
