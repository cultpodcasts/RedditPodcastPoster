using Api.Dtos;
using Api.Models;
using Api.Services.Podcasts;
using Microsoft.Azure.Functions.Worker.Http;

namespace Api.Handlers.Podcasts;

/// <summary>Query: 200 with the plan (also when the write would refuse it), 500 when the reads failed.</summary>
public interface IPostPodcastKindTransferPreviewHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, PodcastKindTransferCommand command, CancellationToken c);
}

public class PostPodcastKindTransferPreviewHandler(IPodcastKindTransferService service) : IPostPodcastKindTransferPreviewHandler
{
    public async Task<HttpResponseData> Handle(IHandlerContext ctx, PodcastKindTransferCommand command, CancellationToken c)
    {
        if (command.Request.TargetKind is not ({ } kind) || !Enum.IsDefined(kind))
        {
            return await ctx.BadRequest(
                ApiErrorResponse.Failure("targetKind must be TvShow or NewsOrganisation"), c);
        }

        return await service.PreviewAsync(command.PodcastId, command.Request.TargetKind!.Value, c) is { } preview ? await ctx.Ok(preview, c) : ctx.InternalError();
    }
}
