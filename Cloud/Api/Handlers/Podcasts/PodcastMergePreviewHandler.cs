using Api.Dtos;
using Api.Models;
using Api.Services.Podcasts;
using Microsoft.Azure.Functions.Worker.Http;

namespace Api.Handlers.Podcasts;

public interface IGetPodcastMergePreviewHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, Guid targetId, CancellationToken c);
}

/// <summary>Query: the merge dry run; changes nothing.</summary>
public class GetPodcastMergePreviewHandler(IPodcastMergePreviewService previewService) : IGetPodcastMergePreviewHandler
{
    public async Task<HttpResponseData> Handle(IHandlerContext ctx, Guid targetId, CancellationToken c)
    {
        if (!Guid.TryParse(ctx.Query("sourceId"), out var sourceId) || sourceId == Guid.Empty)
        {
            return await ctx.BadRequest(ApiErrorResponse.Failure("sourceId must be a podcast id"), c);
        }

        var result = await previewService.PreviewAsync(targetId, sourceId, c);
        return result.Status switch
        {
            PodcastMergePreviewStatus.Ok => await ctx.Ok(result.Preview!, c),
            PodcastMergePreviewStatus.BadRequest =>
                await ctx.BadRequest(ApiErrorResponse.Failure(result.Error ?? "Bad request"), c),
            PodcastMergePreviewStatus.NotFound =>
                await ctx.NotFound(ApiErrorResponse.Failure(result.Error ?? "Not found"), c),
            _ => ctx.InternalError()
        };
    }
}
