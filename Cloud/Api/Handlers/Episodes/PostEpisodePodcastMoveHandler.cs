using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Api.Dtos;
using Api.Dtos.Extensions;
using Api.Models;
using Api.Services.Episodes;

namespace Api.Handlers.Episodes;

public class PostEpisodePodcastMoveHandler(
    IEpisodePodcastMoveService episodePodcastMoveService,
    ILogger<PostEpisodePodcastMoveHandler> logger) : IPostEpisodePodcastMoveHandler
{
    public async Task<HttpResponseData> Handle(
        IHandlerContext ctx,
        EpisodePodcastMoveCommand command,
        CancellationToken cancellationToken)
    {
        var result = await episodePodcastMoveService.MoveAsync(command, cancellationToken);
        return result.Status switch
        {
            EpisodePodcastMoveStatus.Accepted =>
                await ctx.Accepted(result.ToDto(), cancellationToken),
            EpisodePodcastMoveStatus.NotFound =>
                await ctx.NotFound(new
                {
                    podcastId = command.PodcastId,
                    episodeId = command.EpisodeId,
                    targetPodcastId = command.Request.TargetPodcastId,
                    error = result.Error
                }, cancellationToken),
            EpisodePodcastMoveStatus.Conflict =>
                await ctx.Conflict(result.ToDto(), cancellationToken),
            EpisodePodcastMoveStatus.BadRequest =>
                await ctx.BadRequest(ApiErrorResponse.Failure(result.Error ?? "Invalid request"), cancellationToken),
            EpisodePodcastMoveStatus.Failed =>
                await ctx.InternalError(result.ToDto(), cancellationToken),
            _ => await LogAndFail(ctx, cancellationToken)
        };
    }

    private async Task<HttpResponseData> LogAndFail(IHandlerContext ctx, CancellationToken cancellationToken)
    {
        logger.LogError("Episode to podcast move failed with unexpected status.");
        return await ctx.InternalError(ApiErrorResponse.Failure("Unable to move episode to another podcast"),
            cancellationToken);
    }
}
