using System.Net;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Api.Dtos;
using Api.Dtos.Extensions;
using Api.Models;
using Api.Services.Discovery;
using Api.Services.Episodes;

namespace Api.Handlers.Episodes;

public class PublishEpisodeHandler(
    IEpisodePublishService episodePublishService,
    ILogger<PublishEpisodeHandler> logger) : IPublishEpisodeHandler
{
    internal const string XPostForbiddenMessage =
        "Only a supervisor or admin can post to X. Nothing was published: send the request again without X.";

    public async Task<HttpResponseData> Handle(
        IHandlerContext ctx,
        EpisodePublishRequestWrapper publishRequest,
        CancellationToken c)
    {
        // #2321: a post to X costs money, so only a supervisor or admin may make one. The whole request is refused,
        // before anything is posted; publishing without tweet stays open to every curator.
        if (publishRequest.EpisodePublishRequest.Tweet && !MayPostToX(ctx))
        {
            logger.LogWarning("Refusing to post episode '{EpisodeId}' to X: the caller is not a supervisor or admin.",
                publishRequest.EpisodeId);
            return await ctx.Json(HttpStatusCode.Forbidden,
                new EpisodePublishResponse(publishRequest.PodcastId ?? Guid.Empty) { Message = XPostForbiddenMessage },
                c);
        }

        var result = await episodePublishService.PublishAsync(publishRequest, c);

        return result.Status switch
        {
            EpisodePublishStatus.Ok =>
                await ctx.Ok(result.Outcome!.ToDto(), c),
            EpisodePublishStatus.BadRequest =>
                await ctx.BadRequest(result.Outcome!.ToDto(), c),
            EpisodePublishStatus.NotFound =>
                ctx.NotFound(),
            EpisodePublishStatus.Failed =>
                ctx.InternalError(),
            _ => LogAndFail(ctx)
        };
    }

    /// <summary>A <c>curate:supervised</c> caller never qualifies, whatever else the token holds.</summary>
    private static bool MayPostToX(IHandlerContext ctx) =>
        !ctx.HasScope(DiscoveryPermissions.CurateSupervised) &&
        (ctx.HasScope(DiscoveryPermissions.Supervise) || ctx.HasScope(DiscoveryPermissions.Admin));

    private HttpResponseData LogAndFail(IHandlerContext ctx)
    {
        logger.LogError("Episode publish failed with unexpected status.");
        return ctx.InternalError();
    }
}
