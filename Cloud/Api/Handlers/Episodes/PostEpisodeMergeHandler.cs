using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Api.Dtos;
using Api.Dtos.Extensions;
using Api.Models;
using Api.Services.Episodes;

namespace Api.Handlers.Episodes;

public class PostEpisodeMergeHandler(
    IEpisodeMergeService episodeMergeService,
    ILogger<PostEpisodeMergeHandler> logger) : IPostEpisodeMergeHandler
{
    public async Task<HttpResponseData> Handle(
        IHandlerContext ctx,
        EpisodeMergeCommand command,
        CancellationToken cancellationToken)
    {
        var result = await episodeMergeService.MergeAsync(command, cancellationToken);
        return result.Status switch
        {
            EpisodeMergeStatus.Accepted =>
                await ctx.Accepted(result.ToDto(), cancellationToken),
            EpisodeMergeStatus.NotFound =>
                await ctx.NotFound(
                    new { podcastId = command.PodcastId, episodeId = command.TargetEpisodeId, error = result.Error },
                    cancellationToken),
            EpisodeMergeStatus.Conflict =>
                await ctx.Conflict(result.ToDto(), cancellationToken),
            EpisodeMergeStatus.BadRequest =>
                await ctx.BadRequest(ApiErrorResponse.Failure(result.Error ?? "Invalid request"), cancellationToken),
            EpisodeMergeStatus.Failed =>
                await ctx.InternalError(result.ToDto(), cancellationToken),
            _ => await LogAndFail(ctx, cancellationToken)
        };
    }

    private async Task<HttpResponseData> LogAndFail(IHandlerContext ctx, CancellationToken cancellationToken)
    {
        logger.LogError("Episode merge failed with unexpected status.");
        return await ctx.InternalError(ApiErrorResponse.Failure("Unable to merge episodes"), cancellationToken);
    }
}
