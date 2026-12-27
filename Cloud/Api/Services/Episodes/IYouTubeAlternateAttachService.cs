using Api.Models;

namespace Api.Services.Episodes;

public interface IYouTubeAlternateAttachService
{
    /// <summary>What the attach would do; writes nothing. Null when the reads failed.</summary>
    Task<Api.Dtos.PlayableMovePreviewResponse?> PreviewAsync(
        EpisodeYouTubeAlternateAttachCommand command,
        CancellationToken cancellationToken);

    Task<EpisodeYouTubeAlternateAttachResult> AttachAsync(
        EpisodeYouTubeAlternateAttachCommand command,
        CancellationToken cancellationToken);
}
