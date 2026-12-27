using System.Net;
using Api.Dtos;
using Api.Models;
using Api.Services.News;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;

namespace Api.Handlers.News;

public class PostNewsShowHandler(
    INewsShowService newsShowService,
    ILogger<PostNewsShowHandler> logger) : IPostNewsShowHandler
{
    public async Task<HttpResponseData> Handle(
        IHandlerContext ctx,
        NewsShowChangeRequestWrapper request,
        CancellationToken c)
    {
        var result = await newsShowService.UpdateAsync(request, c);

        return result.Status switch
        {
            NewsShowUpdateStatus.Accepted =>
                ctx.Accepted(),
            NewsShowUpdateStatus.NotFound =>
                await ctx.NotFound(new { id = request.NewsShowId }, c),
            NewsShowUpdateStatus.BadRequest when result.Code != null =>
                await ctx.BadRequest(new { message = result.Message, code = result.Code }, c),
            NewsShowUpdateStatus.BadRequest =>
                await ctx.BadRequest(new { message = result.Message }, c),
            NewsShowUpdateStatus.ServiceUnavailable =>
                await ctx.Json(HttpStatusCode.ServiceUnavailable,
                    new { message = result.Message, code = result.Code, retryable = true }, c),
            NewsShowUpdateStatus.Conflict =>
                await ctx.Conflict(new { message = result.Message, ids = result.ConflictingIds }, c),
            NewsShowUpdateStatus.Failed =>
                await ctx.InternalError(ApiErrorResponse.Failure("Unable to update news show"), c),
            _ => await LogAndFail(ctx, c)
        };
    }

    private async Task<HttpResponseData> LogAndFail(IHandlerContext ctx, CancellationToken c)
    {
        logger.LogError("News show update failed with unexpected status.");
        return await ctx.InternalError(ApiErrorResponse.Failure("Unable to update news show"), c);
    }
}
