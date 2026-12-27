using Api.Models;

namespace Api.Services.Podcasts;

/// <summary>
/// The queue worker's seam: runs (or resumes) the job a message names, batch by batch, persisting progress after every batch.
/// </summary>
public interface IPodcastBacklogConfirmProcessor
{
    Task ProcessAsync(PodcastBacklogConfirmQueueMessage message, CancellationToken cancellationToken);
}
