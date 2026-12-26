using Api.Dtos;
using Api.Models;
using Api.Services.News;
using Microsoft.Azure.Functions.Worker.Http;

namespace Api.Handlers.News;

/// <summary>
/// POST newsshow/reports/clear/preview. A query: 200 with the plan (also when the write would refuse it), 400 for an
/// invalid body, 500 when the reads failed.
/// </summary>
public class PostNewsReportShowClearPreviewHandler(INewsReportShowClearPreviewService previewService)
    : IPostNewsReportShowClearPreviewHandler
{
    public async Task<HttpResponseData> Handle(
        IHandlerContext ctx,
        NewsReportNewsShowMoveCommand command,
        CancellationToken cancellationToken)
    {
        var preview = await previewService.PreviewAsync(command, cancellationToken);
        return preview.Status switch
        {
            NewsReportShowClearPreviewStatus.Planned => await ctx.Ok(ToDto(preview), cancellationToken),
            NewsReportShowClearPreviewStatus.BadRequest =>
                await ctx.BadRequest(ApiErrorResponse.Failure(preview.Error ?? "Invalid request"), cancellationToken),
            _ => await ctx.InternalError(ApiErrorResponse.Failure("Unable to preview the clear"), cancellationToken)
        };
    }

    private static NewsReportShowClearPreviewResponse ToDto(NewsReportShowClearPreview preview)
    {
        var classification = preview.Classification!;
        var accepted = preview.Error is null;
        return new NewsReportShowClearPreviewResponse
        {
            WouldBeAccepted = accepted,
            // A refused request writes nothing, so nothing "would be cleared".
            Reports = accepted
                ?
                [
                    .. classification.ToClear.Select(report => new NewsReportShowClearPreviewItem
                    {
                        ReportId = report.Id,
                        NewsOrganisationId = report.NewsOrganisationId,
                        NewsShowId = report.NewsShowId,
                        NewsShowName = report.NewsShowName
                    })
                ]
                : [],
            AlreadyClearedReportIds = [.. classification.AlreadyCleared],
            NotFoundReportIds = [.. classification.NotFound],
            ConflictReportIds = [.. classification.Conflicts],
            Error = preview.Error
        };
    }
}
