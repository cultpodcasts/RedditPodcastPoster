using Api.Dtos;
using Api.Models;
using Api.Services.Episodes;
using Microsoft.Azure.Functions.Worker.Http;

namespace Api.Handlers.Episodes;

/// <summary>Query: 200 with the plan (also when the write would refuse it), 500 when the reads failed.</summary>
public interface IPostEpisodeFilmMovePreviewHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, EpisodeFilmMoveCommand command, CancellationToken c);
}

public class PostEpisodeFilmMovePreviewHandler(IEpisodeFilmMoveService service) : IPostEpisodeFilmMovePreviewHandler
{
    public async Task<HttpResponseData> Handle(IHandlerContext ctx, EpisodeFilmMoveCommand command, CancellationToken c)
    {
        return await service.PreviewAsync(command, c) is { } preview ? await ctx.Ok(preview, c) : ctx.InternalError();
    }
}

/// <summary>Query: 200 with the plan (also when the write would refuse it), 500 when the reads failed.</summary>
public interface IPostEpisodeYouTubeAlternatePreviewHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, EpisodeYouTubeAlternateAttachCommand command, CancellationToken c);
}

public class PostEpisodeYouTubeAlternatePreviewHandler(IYouTubeAlternateAttachService service) : IPostEpisodeYouTubeAlternatePreviewHandler
{
    public async Task<HttpResponseData> Handle(IHandlerContext ctx, EpisodeYouTubeAlternateAttachCommand command, CancellationToken c)
    {
        return await service.PreviewAsync(command, c) is { } preview ? await ctx.Ok(preview, c) : ctx.InternalError();
    }
}
