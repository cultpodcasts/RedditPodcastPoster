using Api.Models;

namespace Api.Services.News;

public interface INewsReportFilmMoveService
{
    /// <summary>What the move would do; writes nothing. Null when the reads failed.</summary>
    Task<Api.Dtos.PlayableMovePreviewResponse?> PreviewAsync(
        NewsReportFilmMoveCommand command,
        CancellationToken cancellationToken);

    Task<EpisodeFilmMoveResult> MoveAsync(NewsReportFilmMoveCommand command, CancellationToken cancellationToken);
}
