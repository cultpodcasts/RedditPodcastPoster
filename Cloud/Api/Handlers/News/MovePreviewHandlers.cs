using Api.Dtos;
using Api.Models;
using Api.Services.News;
using Microsoft.Azure.Functions.Worker.Http;

namespace Api.Handlers.News;

/// <summary>Query: 200 with the plan (also when the write would refuse it), 500 when the reads failed.</summary>
public interface IPostNewsReportNewsShowMovePreviewHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, NewsReportNewsShowMoveCommand command, CancellationToken c);
}

public class PostNewsReportNewsShowMovePreviewHandler(INewsReportNewsShowMoveService service) : IPostNewsReportNewsShowMovePreviewHandler
{
    public async Task<HttpResponseData> Handle(IHandlerContext ctx, NewsReportNewsShowMoveCommand command, CancellationToken c)
    {
        if (NewsReportNewsShowMoveService.Validate(command) is { } invalid)
        {
            return await ctx.BadRequest(ApiErrorResponse.Failure(invalid.Error!), c);
        }

        return await service.PreviewAsync(command, c) is { } preview ? await ctx.Ok(preview, c) : ctx.InternalError();
    }
}

/// <summary>Query: 200 with the plan (also when the write would refuse it), 500 when the reads failed.</summary>
public interface IPostNewsReportFilmMovePreviewHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, NewsReportFilmMoveCommand command, CancellationToken c);
}

public class PostNewsReportFilmMovePreviewHandler(INewsReportFilmMoveService service) : IPostNewsReportFilmMovePreviewHandler
{
    public async Task<HttpResponseData> Handle(IHandlerContext ctx, NewsReportFilmMoveCommand command, CancellationToken c)
    {
        return await service.PreviewAsync(command, c) is { } preview ? await ctx.Ok(preview, c) : ctx.InternalError();
    }
}

/// <summary>Query: 200 with the plan (also when the write would refuse it), 500 when the reads failed.</summary>
public interface IPostNewsShowChangePreviewHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, NewsShowChangeRequestWrapper request, CancellationToken c);
}

public class PostNewsShowChangePreviewHandler(INewsShowService service) : IPostNewsShowChangePreviewHandler
{
    public async Task<HttpResponseData> Handle(IHandlerContext ctx, NewsShowChangeRequestWrapper request, CancellationToken c)
    {
        return await service.PreviewUpdateAsync(request, c) is { } preview ? await ctx.Ok(preview, c) : ctx.InternalError();
    }
}
