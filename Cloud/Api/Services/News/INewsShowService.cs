using Api.Models;

namespace Api.Services.News;

public interface INewsShowService
{
    Task<NewsShowCreateResult> CreateAsync(NewsShowCreateCommand request, CancellationToken cancellationToken);
    Task<NewsShowGetResult> GetAsync(string identifier, CancellationToken cancellationToken);
    Task<NewsShowListResult> ListByOrganisationAsync(Guid newsOrganisationId, CancellationToken cancellationToken);
    /// <summary>What <see cref="UpdateAsync"/> would do; saves nothing. Null when the reads failed.</summary>
    Task<Api.Dtos.NewsShowChangePreviewResponse?> PreviewUpdateAsync(
        NewsShowChangeRequestWrapper request,
        CancellationToken cancellationToken);

    Task<NewsShowUpdateResult> UpdateAsync(NewsShowChangeRequestWrapper request, CancellationToken cancellationToken);
}
