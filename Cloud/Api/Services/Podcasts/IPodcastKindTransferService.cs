using Api.Models;

namespace Api.Services.Podcasts;

public interface IPodcastKindTransferService
{
    /// <summary>What a transfer would do; writes nothing. Null when the reads failed.</summary>
    Task<Api.Dtos.PodcastKindTransferPreviewResponse?> PreviewAsync(
        Guid podcastId,
        RedditPodcastPoster.Models.Catalogue.CatalogueParentKind targetKind,
        CancellationToken cancellationToken);

    Task<PodcastKindTransferResult> TransferAsync(
        Guid podcastId,
        PodcastKindTransferRequest request,
        CancellationToken cancellationToken);
}
