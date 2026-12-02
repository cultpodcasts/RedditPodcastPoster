using Api.Models;

namespace Api.Services.News;

public interface INewsReportNewsShowMoveService
{
    Task<NewsReportNewsShowMoveResult> MoveAsync(
        NewsReportNewsShowMoveCommand command,
        CancellationToken cancellationToken);
}
