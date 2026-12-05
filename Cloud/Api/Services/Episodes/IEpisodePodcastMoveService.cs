using Api.Models;

namespace Api.Services.Episodes;

public interface IEpisodePodcastMoveService
{
    Task<EpisodePodcastMoveResult> MoveAsync(EpisodePodcastMoveCommand command, CancellationToken cancellationToken);
}
