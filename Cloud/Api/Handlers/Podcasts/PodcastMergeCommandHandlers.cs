using Api.Dtos;
using Api.Models;
using Api.Services.Podcasts;
using Microsoft.Azure.Functions.Worker.Http;

namespace Api.Handlers.Podcasts;

public interface IPostPodcastMergeHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, PodcastMergeCommand command, CancellationToken c);
}

/// <summary>Command: queues the merge and answers 202 with where to read its state.</summary>
public class PostPodcastMergeHandler(IPodcastMergeEnqueueService enqueueService) : IPostPodcastMergeHandler
{
    public async Task<HttpResponseData> Handle(IHandlerContext ctx, PodcastMergeCommand command, CancellationToken c)
    {
        if (command.SourceId == Guid.Empty)
        {
            return await ctx.BadRequest(ApiErrorResponse.Failure("sourceId must be a podcast id"), c);
        }

        var result = await enqueueService.EnqueueAsync(command, c);
        return result.Status switch
        {
            PodcastMergeEnqueueStatus.Queued => await ctx.Accepted(
                new PodcastMergeAcceptedResponse
                {
                    MergeId = result.MergeId!.Value,
                    StatusPath = $"podcast/{command.TargetId:D}/merge/{result.MergeId:D}"
                }, c),
            PodcastMergeEnqueueStatus.BadRequest =>
                await ctx.BadRequest(ApiErrorResponse.Failure(result.Error ?? "Bad request"), c),
            PodcastMergeEnqueueStatus.NotFound =>
                await ctx.NotFound(ApiErrorResponse.Failure(result.Error ?? "Not found"), c),
            PodcastMergeEnqueueStatus.Conflict =>
                await ctx.Conflict(ApiErrorResponse.Failure(result.Error ?? "Conflict"), c),
            _ => await ctx.InternalError(ApiErrorResponse.Failure("Unable to queue the merge"), c)
        };
    }
}

public interface IPostPodcastMergeUndoHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, PodcastMergeUndoCommand command, CancellationToken c);
}

/// <summary>Command: queues the undo and answers 202 with where to read its state.</summary>
public class PostPodcastMergeUndoHandler(IPodcastMergeUndoService undoService) : IPostPodcastMergeUndoHandler
{
    public async Task<HttpResponseData> Handle(IHandlerContext ctx, PodcastMergeUndoCommand command,
        CancellationToken c)
    {
        var result = await undoService.EnqueueAsync(command, c);
        return result.Status switch
        {
            PodcastMergeEnqueueStatus.Queued => await ctx.Accepted(
                new PodcastMergeUndoAcceptedResponse
                {
                    StatusPath = $"podcast/{command.TargetId:D}/merge/{command.MergeId:D}"
                }, c),
            PodcastMergeEnqueueStatus.NotFound =>
                await ctx.NotFound(ApiErrorResponse.Failure(result.Error ?? "Not found"), c),
            PodcastMergeEnqueueStatus.Conflict =>
                await ctx.Conflict(ApiErrorResponse.Failure(result.Error ?? "Conflict"), c),
            _ => await ctx.InternalError(ApiErrorResponse.Failure("Unable to queue the undo"), c)
        };
    }
}

public interface IGetPodcastMergeStatusHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, PodcastMergeStatusQuery query, CancellationToken c);
}

public class GetPodcastMergeStatusHandler(IPodcastMergeStatusService statusService) : IGetPodcastMergeStatusHandler
{
    public async Task<HttpResponseData> Handle(
        IHandlerContext ctx, PodcastMergeStatusQuery query, CancellationToken c) =>
        await statusService.GetAsync(query) is { } status
            ? await ctx.Ok(status, c)
            : await ctx.NotFound(ApiErrorResponse.Failure("Merge not found"), c);
}
