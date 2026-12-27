using System.Net;
using Microsoft.Azure.Cosmos;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.Persistence.Repositories;

/// <summary>Jobs in <c>ParentMergeJobs</c> (partition = id = merge id). Every write restarts the 7 day clock.</summary>
public sealed class ParentMergeJobStore(Container jobsContainer) : IParentMergeJobStore
{
    public async Task<ParentMergeJob?> Get(Guid mergeId)
    {
        try
        {
            var response = await jobsContainer.ReadItemAsync<ParentMergeJob>(
                mergeId.ToString(), new PartitionKey(mergeId.ToString()));
            return response.Resource;
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task Save(ParentMergeJob job)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(job.Id, Guid.Empty);
        job.TimeToLiveSeconds = ParentMergeJob.DefaultTimeToLiveSeconds;
        await jobsContainer.UpsertItemAsync(job, new PartitionKey(job.Id.ToString()));
    }
}
