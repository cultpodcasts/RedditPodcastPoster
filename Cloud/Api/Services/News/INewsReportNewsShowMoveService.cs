using Api.Models;

namespace Api.Services.News;

public interface INewsReportNewsShowMoveService
{
    /// <summary>What a move to a show would do; writes nothing. Null when the reads failed.</summary>
    Task<Api.Dtos.NewsReportNewsShowMovePreviewResponse?> PreviewAsync(
        NewsReportNewsShowMoveCommand command,
        CancellationToken cancellationToken);

    Task<NewsReportNewsShowMoveResult> MoveAsync(
        NewsReportNewsShowMoveCommand command,
        CancellationToken cancellationToken);
}
