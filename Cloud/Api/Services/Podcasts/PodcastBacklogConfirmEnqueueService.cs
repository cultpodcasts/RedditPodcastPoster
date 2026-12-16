using Api.Models;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Indexing.Services;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace Api.Services.Podcasts;

public class PodcastBacklogConfirmEnqueueService(
    IIndexer indexer,
    IBacklogConfirmJobStore jobStore,
    IIndexPreviewHandoffStore handoffStore,
    IPodcastBacklogConfirmQueue queue,
    TimeProvider timeProvider,
    ILogger<PodcastBacklogConfirmEnqueueService> logger) : IPodcastBacklogConfirmEnqueueService
{
    public Task<PodcastBacklogConfirmEnqueueResult> EnqueueAsync(
        PodcastBacklogIndexRequest request,
        CancellationToken cancellationToken) => throw new NotImplementedException();
}
