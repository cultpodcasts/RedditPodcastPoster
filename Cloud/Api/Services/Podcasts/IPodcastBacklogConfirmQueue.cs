using Api.Models;

namespace Api.Services.Podcasts;

public interface IPodcastBacklogConfirmQueue
{
    Task EnqueueAsync(PodcastBacklogConfirmQueueMessage message, CancellationToken cancellationToken);
}
