using Microsoft.Azure.Functions.Worker.Http;
using Api.Dtos;
using Api.Dtos.Extensions;
using Api.Models;
using Api.Services.News;

namespace Api.Handlers.News;

/// <summary>
/// POST newsshow/{newsShowId}/reports/move. A command outcome, not the read model: 202 on success, 404 / 409 with
/// the per-id lists when the request was refused (nothing written), 400 for an invalid body, and 500 when the move
/// did not finish (source reports kept).
/// </summary>
public class PostNewsReportNewsShowMoveHandler(INewsReportNewsShowMoveService moveService)
    : IPostNewsReportNewsShowMoveHandler
{
    public async Task<HttpResponseData> Handle(
        IHandlerContext ctx,
        NewsReportNewsShowMoveCommand command,
        CancellationToken cancellationToken)
    {
        var result = await moveService.MoveAsync(command, cancellationToken);
        return result.Status switch
        {
            NewsReportNewsShowMoveStatus.Accepted => await ctx.Accepted(result.ToDto(), cancellationToken),
            NewsReportNewsShowMoveStatus.NotFound => await ctx.NotFound(result.ToDto(), cancellationToken),
            NewsReportNewsShowMoveStatus.Conflict => await ctx.Conflict(result.ToDto(), cancellationToken),
            NewsReportNewsShowMoveStatus.BadRequest =>
                await ctx.BadRequest(ApiErrorResponse.Failure(result.Error ?? "Invalid request"), cancellationToken),
            _ => await ctx.InternalError(result.ToDto(), cancellationToken)
        };
    }
}
