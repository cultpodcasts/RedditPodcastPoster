using Api.Models;

namespace Api.Dtos.Extensions;

public static class TvShowNewsShowMoveExtensions
{
    public static TvShowNewsShowMoveCommand ToCommand(
        this TvShowNewsShowMoveRequest? request,
        Guid tvShowId) =>
        new(tvShowId, request?.NewsOrganisationId ?? Guid.Empty, request?.NewsShowName);

    public static TvShowNewsShowMoveResponse ToDto(this TvShowNewsShowMoveResult result) =>
        new()
        {
            TvShowId = result.TvShowId,
            NewsShowId = result.NewsShowId,
            NewsShowName = result.NewsShowName,
            MovedReportIds = [.. result.MovedReportIds ?? []],
            Error = result.Error,
            Retryable = result.Retryable ? true : null
        };
}
