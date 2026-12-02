using Api.Dtos;
using Api.Dtos.Extensions;
using Api.Models;
using Api.Services.News;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;

namespace Api.Handlers.News;

/// <summary>
/// POST newsshow (#1642). CQRS command: returns 202 with id/name/org command outcome (client GETs `/newsshow/{id}`),
/// never the full aggregate. 404 when the organisation is missing, 400 for an invalid request, 409 with the existing
/// show on a name clash, or 409 with <c>message</c> and <c>retryable: true</c> while the organisation is being indexed
/// or deleted (nothing written), 500 failed.
/// </summary>
public class PostNewsShowCreateHandler(
    INewsShowService newsShowService,
    ILogger<PostNewsShowCreateHandler> logger) : IPostNewsShowCreateHandler
{
    public async Task<HttpResponseData> Handle(
        IHandlerContext ctx,
        NewsShowCreateCommand request,
        CancellationToken c)
    {
        var result = await newsShowService.CreateAsync(request, c);

        return result.Status switch
        {
            NewsShowCreateStatus.Accepted =>
                await ctx.Accepted(result.ToDto(), c),
            NewsShowCreateStatus.OrganisationNotFound =>
                await ctx.NotFound(ApiErrorResponse.Failure(result.Error ?? "News organisation was not found"), c),
            NewsShowCreateStatus.BadRequest =>
                await ctx.BadRequest(ApiErrorResponse.Failure(result.Error ?? "Invalid request"), c),
            NewsShowCreateStatus.Conflict =>
                await ctx.Conflict(result.ToDto(), c),
            NewsShowCreateStatus.Busy =>
                await ctx.Conflict(new { message = result.Error, retryable = true }, c),
            NewsShowCreateStatus.Failed =>
                await ctx.InternalError(ApiErrorResponse.Failure("Unable to create news show"), c),
            _ => await LogAndFail(ctx, c)
        };
    }

    private async Task<HttpResponseData> LogAndFail(IHandlerContext ctx, CancellationToken c)
    {
        logger.LogError("News show create failed with unexpected status.");
        return await ctx.InternalError(ApiErrorResponse.Failure("Unable to create news show"), c);
    }
}
