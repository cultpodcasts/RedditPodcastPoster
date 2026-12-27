using Api.Models;

namespace Api.Services.Podcasts;

/// <summary>
/// Command: accepts a backlog confirm. Validates the podcast, refuses while a fresh job holds the podcast, answers
/// <c>PreviewExpired</c> synchronously when a confirm of a preview finds no live hand-off, saves a Queued job
/// (resuming an earlier job of the same preview) and enqueues the worker message. The work runs after the request returns.
/// </summary>
public interface IPodcastBacklogConfirmEnqueueService
{
    Task<PodcastBacklogConfirmEnqueueResult> EnqueueAsync(
        PodcastBacklogIndexRequest request,
        CancellationToken cancellationToken);
}
