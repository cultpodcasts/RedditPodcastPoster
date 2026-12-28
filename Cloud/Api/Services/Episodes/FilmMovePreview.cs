using Api.Dtos;
using Api.Dtos.Extensions;
using Api.Models;

namespace Api.Services.Episodes;

/// <summary>Shapes of the look-only film move previews (#2167).</summary>
public static class FilmMovePreview
{
    public static PlayableMovePreviewResponse Refused(string error, Guid? targetId = null, string? name = null) =>
        new() { Error = error, TargetId = targetId, TargetName = name };

    /// <summary>A new film the write would not create: a bad name, a clash, or an identity to choose.</summary>
    public static PlayableMovePreviewResponse Stopped(EpisodeFilmMoveResult stop) =>
        new()
        {
            CreatesTarget = true,
            TargetId = stop.FilmId,
            TargetName = stop.Name,
            Error = stop.Status switch
            {
                EpisodeFilmMoveStatus.IdentityDecisionRequired => "The curator must choose the film's identity",
                EpisodeFilmMoveStatus.Cancelled => "Cancelled",
                _ => stop.Error
            },
            IdentityDecision = stop.IdentityHold is { } hold ? EpisodeFilmMoveExtensions.ToIdentityDecision(hold) : null,
            Retryable = stop.Retryable ? true : null,
            RedirectKey = stop.RedirectKey,
            RedirectTarget = stop.RedirectTarget
        };
}
