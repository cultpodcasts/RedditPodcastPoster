using Api.Models;

namespace Api.Services.Episodes;

public interface IEpisodeMergeService
{
    Task<EpisodeMergeResult> MergeAsync(EpisodeMergeCommand command, CancellationToken cancellationToken);
}
