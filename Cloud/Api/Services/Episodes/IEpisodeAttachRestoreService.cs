using Api.Models;

namespace Api.Services.Episodes;

public interface IEpisodeAttachRestoreService
{
    Task<EpisodeAttachRestoreResult> RestoreAsync(
        EpisodeAttachRestoreCommand command,
        CancellationToken cancellationToken);
}
