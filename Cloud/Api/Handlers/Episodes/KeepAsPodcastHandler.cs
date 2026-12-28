using Api.Dtos;
using Api.Models;
using Api.Services.Episodes;
using Microsoft.Azure.Functions.Worker.Http;

namespace Api.Handlers.Episodes;

public interface IKeepAsPodcastHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, KeepAsPodcastCommand command, CancellationToken c);
}

/// <summary>Command: empty 202 (#2195).</summary>
public class KeepAsPodcastHandler(IEpisodeKeepAsPodcastService service) : IKeepAsPodcastHandler
{
    public async Task<HttpResponseData> Handle(IHandlerContext ctx, KeepAsPodcastCommand command, CancellationToken c) =>
        await service.SetAsync(command.PodcastId, command.EpisodeId, command.Keep) switch
        {
            EpisodeKeepAsPodcastStatus.Accepted => ctx.Accepted(),
            EpisodeKeepAsPodcastStatus.NotFound =>
                await ctx.NotFound(ApiErrorResponse.Failure("Unable to find the episode"), c),
            _ => await ctx.Conflict(ApiErrorResponse.Failure("The episode changed; send again"), c)
        };
}
