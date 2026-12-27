using System.Text.Json;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.Episodes.TestSupport.Fakes;

/// <summary>
/// In-memory <c>BacklogConfirmJobs</c>: one document per podcast under the deterministic id, stored as a serialised
/// copy (like Cosmos) so a worker mutating its own instance never changes what a reader sees until it saves.
/// Counts every save so rules can assert progress is persisted batch by batch.
/// </summary>
public sealed class InMemoryBacklogConfirmJobStore : IBacklogConfirmJobStore
{
    private readonly Dictionary<Guid, string> _documents = new();

    /// <summary>When set, <see cref="Save"/> throws it once <see cref="SavesBeforeFailure"/> saves have succeeded.</summary>
    public Exception? SaveError { get; set; }

    /// <summary>Saves that succeed before <see cref="SaveError"/> starts to throw.</summary>
    public int SavesBeforeFailure { get; set; }

    /// <summary>Every phase/offset written, in order.</summary>
    public List<(BacklogConfirmJobPhase Phase, int ProcessedEpisodes)> SaveLog { get; } = [];

    public int Saves => SaveLog.Count;

    public Task<BacklogConfirmJob?> Get(Guid podcastId, CancellationToken cancellationToken = default)
    {
        lock (_documents)
        {
            return Task.FromResult(
                _documents.TryGetValue(podcastId, out var json)
                    ? JsonSerializer.Deserialize<BacklogConfirmJob>(json)
                    : null);
        }
    }

    public Task Save(BacklogConfirmJob job, CancellationToken cancellationToken = default)
    {
        lock (_documents)
        {
            if (SaveError != null && SaveLog.Count >= SavesBeforeFailure)
            {
                throw SaveError;
            }

            job.Id = BacklogConfirmJob.IdFor(job.PodcastId);
            job.TimeToLiveSeconds = BacklogConfirmJob.DefaultTimeToLiveSeconds;
            _documents[job.PodcastId] = JsonSerializer.Serialize(job);
            SaveLog.Add((job.Phase, job.ProcessedEpisodes));
        }

        return Task.CompletedTask;
    }

    /// <summary>Synchronous read for hooks that cannot await (the stored copy, as <see cref="Get"/> returns it).</summary>
    public BacklogConfirmJob GetSync(Guid podcastId)
    {
        lock (_documents)
        {
            return JsonSerializer.Deserialize<BacklogConfirmJob>(_documents[podcastId])!;
        }
    }

    /// <summary>Simulates Cosmos TTL deleting the document.</summary>
    public void Expire(Guid podcastId)
    {
        lock (_documents)
        {
            _documents.Remove(podcastId);
        }
    }
}
