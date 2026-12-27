using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Api.Dtos;
using Api.Dtos.Extensions;
using Api.Models;
using Api.Services.Episodes;

namespace Api.Handlers.Episodes;

/// <summary>
/// Command handler: a successful undo is a 202 command outcome, never the episode or target read model (CQRS).
/// </summary>
public class PostEpisodeAttachRestoreHandler(
    IEpisodeAttachRestoreService restoreService,
    ILogger<PostEpisodeAttachRestoreHandler> logger) : IPostEpisodeAttachRestoreHandler
{
    public async Task<HttpResponseData> Handle(
        IHandlerContext ctx,
        EpisodeAttachRestoreCommand command,
        CancellationToken cancellationToken)
    {
        var result = await restoreService.RestoreAsync(command, cancellationToken);
        return result.Status switch
        {
            EpisodeAttachRestoreStatus.Accepted => await ctx.Accepted(result.ToDto(), cancellationToken),
            EpisodeAttachRestoreStatus.NotFound => await ctx.NotFound(
                new
                {
                    podcastId = command.PodcastId,
                    episodeId = command.EpisodeId,
                    targetId = command.Request.TargetId,
                    error = result.Error
                },
                cancellationToken),
            EpisodeAttachRestoreStatus.BadRequest => await ctx.BadRequest(
                ApiErrorResponse.Failure(result.Error ?? "Invalid request"), cancellationToken),
            EpisodeAttachRestoreStatus.Conflict => await ctx.Conflict(result.ToDto(), cancellationToken),
            EpisodeAttachRestoreStatus.Failed => await ctx.InternalError(result.ToDto(), cancellationToken),
            _ => await LogAndFail(ctx, cancellationToken)
        };
    }

    private async Task<HttpResponseData> LogAndFail(IHandlerContext ctx, CancellationToken cancellationToken)
    {
        logger.LogError("Undo-attach failed with unexpected status.");
        return await ctx.InternalError(ApiErrorResponse.Failure("Unable to undo the attach"), cancellationToken);
    }
}
