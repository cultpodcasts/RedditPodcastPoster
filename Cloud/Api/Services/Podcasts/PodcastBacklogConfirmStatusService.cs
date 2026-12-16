using Api.Models;
using RedditPodcastPoster.Indexing.Services;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace Api.Services.Podcasts;

public class PodcastBacklogConfirmStatusService(
    IIndexer indexer,
    IBacklogConfirmJobStore jobStore,
    TimeProvider timeProvider) : IPodcastBacklogConfirmStatusService
{
    public Task<PodcastBacklogConfirmJobStatusResult> GetAsync(
        string podcastName,
        CancellationToken cancellationToken) => throw new NotImplementedException();
}
