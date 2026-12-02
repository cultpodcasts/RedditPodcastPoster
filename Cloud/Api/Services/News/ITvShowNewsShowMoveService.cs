using Api.Models;

namespace Api.Services.News;

public interface ITvShowNewsShowMoveService
{
    Task<TvShowNewsShowMoveResult> MoveAsync(
        TvShowNewsShowMoveCommand command,
        CancellationToken cancellationToken);
}
