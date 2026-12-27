using Api.Models;

namespace Api.Services.News;

public interface INewsShowCreatePreviewService
{
    /// <summary>
    /// What <see cref="INewsShowService.CreateAsync"/> would answer, without creating: status
    /// <see cref="NewsShowCreateStatus.Accepted"/> means it would create the show.
    /// </summary>
    Task<NewsShowCreateResult> PreviewAsync(NewsShowCreateCommand command, CancellationToken cancellationToken);
}
