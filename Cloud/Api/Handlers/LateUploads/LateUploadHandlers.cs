using System.Net;
using Api.Dtos;
using Api.Dtos.Extensions;
using Api.Models;
using Api.Services.Discovery;
using Api.Services.LateUploads;
using Microsoft.Azure.Functions.Worker.Http;

namespace Api.Handlers.LateUploads;

public interface IGetLateUploadsHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, CancellationToken cancellationToken);
}

public interface IPostLateUploadDecideHandler
{
    Task<HttpResponseData> Handle(
        IHandlerContext ctx, LateUploadDecideRoute route, CancellationToken cancellationToken);
}

internal static class LateUploadCallerFactory
{
    public static LateUploadCaller? From(IHandlerContext ctx)
    {
        var review = Api.Handlers.DiscoverySubmissions.SupervisionCallerFactory.From(ctx);
        return review == null
            ? null
            : new LateUploadCaller(
                review,
                ctx.HasScope(DiscoveryPermissions.Curate) || ctx.HasScope(DiscoveryPermissions.Admin),
                ctx.HasScope(DiscoveryPermissions.CurateSupervised),
                ctx.ClaimValues(DiscoveryPermissions.SupervisorsClaim));
    }

    public static Task<HttpResponseData> MissingSubject(IHandlerContext ctx, CancellationToken cancellationToken) =>
        ctx.BadRequest(ApiErrorResponse.Failure("Missing subject."), cancellationToken);
}

/// <summary>Query: the undecided late uploads and their count. Changes nothing.</summary>
public class GetLateUploadsHandler(ILateUploadService service) : IGetLateUploadsHandler
{
    public async Task<HttpResponseData> Handle(IHandlerContext ctx, CancellationToken cancellationToken)
    {
        var caller = LateUploadCallerFactory.From(ctx);
        return caller == null
            ? await LateUploadCallerFactory.MissingSubject(ctx, cancellationToken)
            : await ctx.Ok((await service.ListAsync(caller, cancellationToken)).ToDto(), cancellationToken);
    }
}

/// <summary>Command: decides a held upload, or holds a supervised curator's choice. 202 with no body.</summary>
public class PostLateUploadDecideHandler(ILateUploadService service) : IPostLateUploadDecideHandler
{
    public async Task<HttpResponseData> Handle(
        IHandlerContext ctx, LateUploadDecideRoute route, CancellationToken cancellationToken)
    {
        var caller = LateUploadCallerFactory.From(ctx);
        if (caller == null)
        {
            return await LateUploadCallerFactory.MissingSubject(ctx, cancellationToken);
        }

        var result = await service.DecideAsync(route, caller, cancellationToken);
        var failure = ApiErrorResponse.Failure(result.Error ?? "Unable to apply the choice.");
        return result.Status switch
        {
            LateUploadCommandStatus.Accepted => ctx.Accepted(),
            LateUploadCommandStatus.NotFound => await ctx.NotFound(failure, cancellationToken),
            LateUploadCommandStatus.BadRequest => await ctx.BadRequest(failure, cancellationToken),
            LateUploadCommandStatus.Forbidden =>
                await ctx.Json(HttpStatusCode.Forbidden, failure, cancellationToken),
            LateUploadCommandStatus.Conflict => await ctx.Conflict(failure, cancellationToken),
            _ => await ctx.InternalError(failure, cancellationToken)
        };
    }
}
