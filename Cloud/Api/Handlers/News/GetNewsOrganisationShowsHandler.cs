using Api.Dtos;
using Api.Dtos.Extensions;
using Api.Models;
using Api.Services.News;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;

namespace Api.Handlers.News;

public class GetNewsOrganisationShowsHandler(
    INewsShowService newsShowService,
    ILogger<GetNewsOrganisationShowsHandler> logger) : IGetNewsOrganisationShowsHandler
{
    public async Task<HttpResponseData> Handle(
        IHandlerContext ctx,
        Guid newsOrganisationId,
        CancellationToken c)
    {
        var result = await newsShowService.ListByOrganisationAsync(newsOrganisationId, c);

        return result.Status switch
        {
            NewsShowListStatus.Found =>
                await ctx.Ok(result.Shows!.Select(show => show.ToDto()).ToArray(), c),
            NewsShowListStatus.OrganisationNotFound =>
                await ctx.NotFound(ApiErrorResponse.Failure("News organisation was not found"), c),
            NewsShowListStatus.Failed =>
                await ctx.InternalError(ApiErrorResponse.Failure("Unable to retrieve news shows"), c),
            _ => await LogAndFail(ctx, c)
        };
    }

    private async Task<HttpResponseData> LogAndFail(IHandlerContext ctx, CancellationToken c)
    {
        logger.LogError("News organisation shows list failed with unexpected status.");
        return await ctx.InternalError(ApiErrorResponse.Failure("Unable to retrieve news shows"), c);
    }
}
