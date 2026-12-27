using Api.Models;

namespace Api.Dtos.Extensions;

public static class NewsReportNewsShowMoveExtensions
{
    public static NewsReportNewsShowMoveCommand ToCommand(
        this NewsReportNewsShowMoveRequest? request,
        Guid targetNewsShowId) =>
        new(targetNewsShowId, request?.ReportIds is { } ids ? ids : []);

    public static NewsReportNewsShowMoveCommand ToClearCommand(
        this NewsReportNewsShowMoveRequest? request) =>
        new(null, request?.ReportIds is { } ids ? ids : []);

    public static NewsReportNewsShowMoveResponse ToDto(this NewsReportNewsShowMoveResult result) =>
        new()
        {
            TargetNewsShowId = result.TargetNewsShowId,
            TargetNewsShowName = result.TargetNewsShowName,
            MovedReportIds = [.. result.MovedReportIds ?? []],
            AlreadyMovedReportIds = [.. result.AlreadyMovedReportIds ?? []],
            NotFoundReportIds = [.. result.NotFoundReportIds ?? []],
            ConflictReportIds = [.. result.ConflictReportIds ?? []],
            Error = result.Error,
            Retryable = result.Retryable ? true : null
        };
}
