using Api.Dtos;
using Api.Dtos.Extensions;
using Api.Models;
using Api.Services.TvShows;
using Microsoft.Azure.Functions.Worker.Http;

namespace Api.Handlers.News;

/// <summary>The TV shows that belong to a news organisation: the hub lookup's TV-show half (#1414).</summary>
public class GetNewsOrganisationTvShowsHandler(ITvShowService tvShowService) : IGetNewsOrganisationTvShowsHandler
{
    public async Task<HttpResponseData> Handle(IHandlerContext ctx, Guid newsOrganisationId, CancellationToken c)
    {
        var result = await tvShowService.ListByNewsOrganisationAsync(newsOrganisationId, c);
        return result.Status switch
        {
            TvShowListStatus.Found => await ctx.Ok(result.Shows!.Select(show => show.ToDto()).ToArray(), c),
            TvShowListStatus.OrganisationNotFound =>
                await ctx.NotFound(ApiErrorResponse.Failure("News organisation was not found"), c),
            _ => await ctx.InternalError(ApiErrorResponse.Failure("Unable to retrieve TV shows"), c)
        };
    }
}
