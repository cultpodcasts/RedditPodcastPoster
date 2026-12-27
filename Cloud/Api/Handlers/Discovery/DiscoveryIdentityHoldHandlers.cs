using System.Net;
using Microsoft.Azure.Functions.Worker.Http;
using Api.Dtos;
using Api.Dtos.Extensions;
using Api.Models;
using Api.Services.Discovery;

namespace Api.Handlers.Discovery;

public interface IGetDiscoveryIdentityHoldsHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, CancellationToken cancellationToken);
}

public interface IPostDiscoveryIdentityHoldResolveHandler
{
    Task<HttpResponseData> Handle(
        IHandlerContext ctx, DiscoveryIdentityHoldResolveRoute route, CancellationToken cancellationToken);
}

public interface IPostDiscoveryIdentityHoldDismissHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, Guid holdId, CancellationToken cancellationToken);
}

/// <summary>Query: the open holds and their count (the Discovery tab badge). Changes nothing.</summary>
public class GetDiscoveryIdentityHoldsHandler(IDiscoveryIdentityHoldService holdService)
    : IGetDiscoveryIdentityHoldsHandler
{
    public async Task<HttpResponseData> Handle(IHandlerContext ctx, CancellationToken cancellationToken) =>
        await ctx.Ok((await holdService.ListOpenAsync(cancellationToken)).ToDto(), cancellationToken);
}

/// <summary>
/// Command: re-submits the held result with the chosen podcast. 202 with no body on success (and on a repeat of the
/// same choice); the client GETs the holds again. A supervised curator is refused: ingesting here would bypass the
/// supervisor review that their discovery submit is held for.
/// </summary>
public class PostDiscoveryIdentityHoldResolveHandler(IDiscoveryIdentityHoldService holdService)
    : IPostDiscoveryIdentityHoldResolveHandler
{
    public async Task<HttpResponseData> Handle(
        IHandlerContext ctx, DiscoveryIdentityHoldResolveRoute route, CancellationToken cancellationToken)
    {
        if (ctx.HasScope(DiscoveryPermissions.CurateSupervised))
        {
            return await ctx.Json(
                HttpStatusCode.Forbidden,
                ApiErrorResponse.Failure("A supervised curator cannot resolve a hold; a supervisor must."),
                cancellationToken);
        }

        var result = await holdService.ResolveAsync(route.HoldId, route.PodcastId, cancellationToken);
        return await DiscoveryIdentityHoldResults.Map(ctx, result, cancellationToken);
    }
}

/// <summary>Command: closes the hold without ingesting. 202 with no body; repeating it is accepted.</summary>
public class PostDiscoveryIdentityHoldDismissHandler(IDiscoveryIdentityHoldService holdService)
    : IPostDiscoveryIdentityHoldDismissHandler
{
    public async Task<HttpResponseData> Handle(IHandlerContext ctx, Guid holdId, CancellationToken cancellationToken) =>
        await DiscoveryIdentityHoldResults.Map(
            ctx, await holdService.DismissAsync(holdId, cancellationToken), cancellationToken);
}

internal static class DiscoveryIdentityHoldResults
{
    public static async Task<HttpResponseData> Map(
        IHandlerContext ctx, DiscoveryIdentityHoldCommandResult result, CancellationToken cancellationToken) =>
        result.Status switch
        {
            DiscoveryIdentityHoldCommandStatus.Accepted => ctx.Accepted(),
            DiscoveryIdentityHoldCommandStatus.NotFound =>
                await ctx.NotFound(ApiErrorResponse.Failure(result.Error ?? "Hold was not found."), cancellationToken),
            DiscoveryIdentityHoldCommandStatus.BadRequest =>
                await ctx.BadRequest(ApiErrorResponse.Failure(result.Error ?? "Invalid choice."), cancellationToken),
            DiscoveryIdentityHoldCommandStatus.Conflict =>
                await ctx.Conflict(ApiErrorResponse.Failure(result.Error ?? "The hold is already closed."), cancellationToken),
            _ => await ctx.InternalError(
                ApiErrorResponse.Failure(result.Error ?? "Unable to apply the choice; the hold is still open."),
                cancellationToken)
        };
}
