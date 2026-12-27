using System.Net;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.Persistence.Repositories;

/// <summary>
/// Job per podcast in the dedicated <c>BacklogConfirmJobs</c> container (not LookUps; id =
/// <see cref="BacklogConfirmJob.IdFor"/>, partition = id). Every write is an upsert that sets item <c>ttl</c> to
/// <see cref="BacklogConfirmJob.DefaultTimeToLiveSeconds"/>, so each progress write restarts the clock and a job expires a
/// week after its last write. Cosmos TTL deletes expired jobs, so <see cref="Get"/> returns null for a missing job.
/// </summary>
public sealed class BacklogConfirmJobStore(
    Container jobsContainer,
    ILogger<BacklogConfirmJobStore> logger) : IBacklogConfirmJobStore
{
    /// <returns>The job, or null when none exists (never written, or expired by Cosmos TTL).</returns>
    public async Task<BacklogConfirmJob?> Get(Guid podcastId, CancellationToken cancellationToken = default)
    {
        var id = BacklogConfirmJob.IdFor(podcastId).ToString();
        try
        {
            var response = await jobsContainer.ReadItemAsync<BacklogConfirmJob>(
                id, new PartitionKey(id), cancellationToken: cancellationToken);
            return response.Resource;
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task Save(BacklogConfirmJob job, CancellationToken cancellationToken = default)
    {
        job.Id = BacklogConfirmJob.IdFor(job.PodcastId);
        // Re-asserted on every write so no writer can persist a job that never expires.
        job.TimeToLiveSeconds = BacklogConfirmJob.DefaultTimeToLiveSeconds;
        try
        {
            await jobsContainer.UpsertItemAsync(
                job, new PartitionKey(job.Id.ToString()), cancellationToken: cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(
                ex,
                "{method}: Failed to save backlog-confirm job for podcast '{podcastId}' (phase {phase}).",
                nameof(Save),
                job.PodcastId,
                job.Phase);
            throw;
        }
    }
}
