using Microsoft.Azure.Functions.Worker.Http;
using Api.Dtos;
using Api.Dtos.Extensions;
using Api.Models;
using Api.Services.News;

namespace Api.Handlers.News;

/// <summary>
/// POST tvshow/{tvShowId}/newsshow. A command outcome, not the read model: 202 on success, 404 / 409 when the
/// request was refused (nothing written), 400 for an invalid body, and 500 when the migration did not finish
/// (TV rows kept).
/// </summary>
public class PostTvShowNewsShowMoveHandler(ITvShowNewsShowMoveService moveService)
    : IPostTvShowNewsShowMoveHandler
{
    public async Task<HttpResponseData> Handle(
        IHandlerContext ctx,
        TvShowNewsShowMoveCommand command,
        CancellationToken cancellationToken)
    {
        var result = await moveService.MoveAsync(command, cancellationToken);
        return result.Status switch
        {
            TvShowNewsShowMoveStatus.Accepted => await ctx.Accepted(result.ToDto(), cancellationToken),
            TvShowNewsShowMoveStatus.NotFound => await ctx.NotFound(result.ToDto(), cancellationToken),
            TvShowNewsShowMoveStatus.Conflict => await ctx.Conflict(result.ToDto(), cancellationToken),
            TvShowNewsShowMoveStatus.BadRequest =>
                await ctx.BadRequest(ApiErrorResponse.Failure(result.Error ?? "Invalid request"), cancellationToken),
            _ => await ctx.InternalError(result.ToDto(), cancellationToken)
        };
    }
}
