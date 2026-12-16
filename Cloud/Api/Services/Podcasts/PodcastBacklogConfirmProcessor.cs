using Api.Models;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Indexing.Services;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace Api.Services.Podcasts;

public class PodcastBacklogConfirmProcessor(
    IIndexer indexer,
    IBacklogConfirmJobStore jobStore,
    IIndexPreviewHandoffStore handoffStore,
    IEpisodeSearchIndexerService searchIndexerService,
    TimeProvider timeProvider,
    ILogger<PodcastBacklogConfirmProcessor> logger) : IPodcastBacklogConfirmProcessor
{
    public Task ProcessAsync(PodcastBacklogConfirmQueueMessage message, CancellationToken cancellationToken) =>
        throw new NotImplementedException();
}
