using System.Net;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.Persistence.Repositories;

/// <summary>
/// Job per source podcast in the dedicated <c>ParentKindTransferJobs</c> container (not LookUps; id =
/// <see cref="ParentKindTransferJob.IdFor"/>, partition = id). The single-flight lock marker stays in LookUps
/// (<see cref="Lookups.ParentKindTransferLockStore"/>). Every write is
/// an upsert that sets item <c>ttl</c> to <see cref="ParentKindTransferJob.DefaultTimeToLiveSeconds"/>, so each phase
/// transition restarts the clock and a job expires a week after its last write. Cosmos TTL deletes expired jobs, so
/// <see cref="Get"/> returns null for a missing job and readers tolerate absence (status is then derived from the
/// podcast and the same-id TV show / news organisation).
/// </summary>
public sealed class ParentKindTransferJobStore(
    Container jobsContainer,
    ILogger<ParentKindTransferJobStore> logger) : IParentKindTransferJobStore
{
    /// <returns>The job, or null when none exists (never written, or expired by Cosmos TTL).</returns>
    public async Task<ParentKindTransferJob?> Get(Guid podcastId)
    {
        var id = ParentKindTransferJob.IdFor(podcastId);
        try
        {
            var response = await jobsContainer.ReadItemAsync<ParentKindTransferJob>(
                id.ToString(), new PartitionKey(id.ToString()));
            return response.Resource;
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    /// <remarks>
    /// The container holds only jobs and each expires after a week, so the query is small. The kind is stored by name.
    /// </remarks>
    public IAsyncEnumerable<ParentKindTransferJob> GetByTargetKind(CatalogueParentKind targetKind)
    {
        var query = new QueryDefinition("SELECT * FROM c WHERE c.targetKind = @targetKind")
            .WithParameter("@targetKind", targetKind.ToString());

        return CatalogueFeed.Read(
            jobsContainer.GetItemQueryIterator<ParentKindTransferJob>(query),
            ex => logger.LogError(
                ex, "{method}: Failed to read kind-transfer jobs to '{targetKind}'.",
                nameof(GetByTargetKind), targetKind));
    }

    public async Task Save(ParentKindTransferJob job)
    {
        job.Id = ParentKindTransferJob.IdFor(job.PodcastId);
        // Re-asserted on every write (not only by the model default) so no writer can persist a job that never
        // expires, and so a job re-saved from a document read without ttl gains one.
        job.TimeToLiveSeconds = ParentKindTransferJob.DefaultTimeToLiveSeconds;
        try
        {
            await jobsContainer.UpsertItemAsync(job, new PartitionKey(job.Id.ToString()));
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "{method}: Failed to save kind-transfer job for podcast '{podcastId}' (phase {phase}).",
                nameof(Save),
                job.PodcastId,
                job.Phase);
            throw;
        }
    }
}
