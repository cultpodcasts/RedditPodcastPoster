using Api.Models;

namespace Api.Services.Episodes;

public interface IEpisodeFilmMoveService
{
    /// <summary>What the move would do; writes nothing. Null when the reads failed.</summary>
    Task<Api.Dtos.PlayableMovePreviewResponse?> PreviewAsync(
        EpisodeFilmMoveCommand command,
        CancellationToken cancellationToken);

    Task<EpisodeFilmMoveResult> MoveAsync(EpisodeFilmMoveCommand command, CancellationToken cancellationToken);
}
