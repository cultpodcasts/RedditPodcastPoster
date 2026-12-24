using Api.Models;

namespace Api.Services.Podcasts;

public interface IPodcastMergePreviewService
{
    Task<PodcastMergePreviewResult> PreviewAsync(Guid targetId, Guid sourceId, CancellationToken cancellationToken);
}
