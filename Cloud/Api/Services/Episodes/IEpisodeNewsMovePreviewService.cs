using Api.Models;

namespace Api.Services.Episodes;

public enum EpisodeNewsMovePreviewStatus
{
    Planned,
    BadRequest,
    Failed
}

/// <summary>
/// Outcome of a look-only trial run. <see cref="Refusal"/> is the result the write would give when it would refuse.
/// </summary>
public record EpisodeNewsMovePreview(
    EpisodeNewsMovePreviewStatus Status,
    EpisodeNewsMoveCommand Command,
    Guid? NewsOrganisationId = null,
    string? NewsOrganisationName = null,
    bool WouldCreateOrganisation = false,
    EpisodeNewsMovePlan? Plan = null,
    EpisodeNewsMoveResult? Refusal = null,
    IReadOnlyList<string>? Warnings = null,
    string? Error = null);

public interface IEpisodeNewsMovePreviewService
{
    Task<EpisodeNewsMovePreview> PreviewAsync(EpisodeNewsMoveCommand command, CancellationToken cancellationToken);
}
