using Api.Models;

namespace Api.Services.Podcasts;

/// <summary>Query: the backlog-confirm job of a podcast. Reads only.</summary>
public interface IPodcastBacklogConfirmStatusService
{
    Task<PodcastBacklogConfirmJobStatusResult> GetAsync(string podcastName, CancellationToken cancellationToken);
}
