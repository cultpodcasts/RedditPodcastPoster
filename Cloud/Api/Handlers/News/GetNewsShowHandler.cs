using Api.Dtos;
using Api.Dtos.Extensions;
using Api.Models;
using Api.Services.News;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;

namespace Api.Handlers.News;

public class GetNewsShowHandler(
    INewsShowService newsShowService,
    ILogger<GetNewsShowHandler> logger) : IGetNewsShowHandler
{
    public async Task<HttpResponseData> Handle(
        IHandlerContext ctx,
        string identifier,
        CancellationToken c)
    {
        var result = await newsShowService.GetAsync(identifier, c);

        return result.Status switch
        {
            NewsShowGetStatus.Found =>
                await ctx.Ok(result.NewsShow!.ToDto(), c),
            NewsShowGetStatus.NotFound =>
                await ctx.NotFound(ApiErrorResponse.Failure("Unable to retrieve news show"), c),
            NewsShowGetStatus.Conflict when result.AmbiguousIds != null =>
                await ctx.Conflict(result.AmbiguousIds, c),
            NewsShowGetStatus.Conflict =>
                await ctx.Conflict(ApiErrorResponse.Failure("Unable to retrieve news show"), c),
            NewsShowGetStatus.Failed =>
                await ctx.InternalError(ApiErrorResponse.Failure("Unable to retrieve news show"), c),
            _ => await LogAndFail(ctx, c)
        };
    }

    private async Task<HttpResponseData> LogAndFail(IHandlerContext ctx, CancellationToken c)
    {
        logger.LogError("News show get failed with unexpected status.");
        return await ctx.InternalError(ApiErrorResponse.Failure("Unable to retrieve news show"), c);
    }
}
