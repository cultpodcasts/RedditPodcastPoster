using System.Net;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Api.Dtos;
using Api.Dtos.Extensions;
using Api.Models;
using Api.Services.Podcasts;
using RedditPodcastPoster.Indexing.Models;

namespace Api.Handlers.Podcasts;

public class IndexPodcastHandler(
    IPodcastIndexService podcastIndexService,
    IPodcastBacklogConfirmEnqueueService backlogConfirmEnqueueService,
    IPodcastBacklogConfirmStatusService backlogConfirmStatusService,
    IPodcastBacklogConfirmSyncShim backlogConfirmSyncShim,
    ILogger<IndexPodcastHandler> logger) : IIndexPodcastHandler
{
    public Task<HttpResponseData> Handle(
        IHandlerContext ctx,
        string podcastName,
        CancellationToken c) =>
        Respond(ctx, () => podcastIndexService.IndexAsync(podcastName, c), CatalogueIndexRejection.TimedOutMessage, c);

    /// <summary>
    /// Command (#1668): accepts the backlog confirm and returns 202 with the job id; the work runs in a durable background
    /// job and the client GETs the status route. The only synchronous 200 left is the TEMPORARY compatibility shim
    /// (#1842, removal ticket #1858): no <c>Prefer: respond-async</c> and a small kept preview.
    /// </summary>
    public async Task<HttpResponseData> HandleBacklog(
        IHandlerContext ctx,
        PodcastBacklogIndexRequest request,
        CancellationToken c)
    {
        // TEMPORARY (#1842): the shim answers the old synchronous outcome for a small kept preview when the caller did not
        // send Prefer: respond-async; null means the durable job path below answers exactly as in #1668.
        var inline = await backlogConfirmSyncShim.TryRunAsync(request, c);
        if (inline is not null)
        {
            return await Respond(ctx, () => Task.FromResult(inline), CatalogueIndexRejection.BacklogTimedOutMessage, c);
        }

        var result = await backlogConfirmEnqueueService.EnqueueAsync(request, c);
        return result.Status switch
        {
            PodcastBacklogConfirmEnqueueStatus.Queued =>
                await ctx.Accepted(result.ToDto(), c),
            PodcastBacklogConfirmEnqueueStatus.NotFound =>
                await ctx.NotFound(new IndexPodcastResponse { IndexStatus = IndexStatus.NotFound }, c),
            PodcastBacklogConfirmEnqueueStatus.NotPerformed =>
                await ctx.BadRequest(new IndexPodcastResponse { IndexStatus = IndexStatus.NotPerformed }, c),
            PodcastBacklogConfirmEnqueueStatus.AlreadyRunning =>
                await ctx.Conflict(new CatalogueIndexRejection
                {
                    Reason = CatalogueIndexRejection.IndexingInProgress,
                    Message = CatalogueIndexRejection.IndexingInProgressMessage
                }, c),
            PodcastBacklogConfirmEnqueueStatus.PreviewExpired =>
                await ctx.Conflict(new CatalogueIndexRejection
                {
                    Reason = CatalogueIndexRejection.PreviewExpired,
                    Message = CatalogueIndexRejection.PreviewExpiredMessage
                }, c),
            _ => await ctx.InternalError(ApiErrorResponse.Failure("Unable to start the backlog index"), c)
        };
    }

    /// <summary>Query: the backlog-confirm job of the podcast (#1668). Reads only.</summary>
    public async Task<HttpResponseData> HandleBacklogStatus(
        IHandlerContext ctx,
        string podcastName,
        CancellationToken c)
    {
        var result = await backlogConfirmStatusService.GetAsync(podcastName, c);
        return result.Status switch
        {
            PodcastBacklogConfirmJobQueryStatus.NotFound =>
                await ctx.NotFound(new IndexPodcastResponse { IndexStatus = IndexStatus.NotFound }, c),
            PodcastBacklogConfirmJobQueryStatus.NotPerformed =>
                await ctx.BadRequest(new IndexPodcastResponse { IndexStatus = IndexStatus.NotPerformed }, c),
            _ => await ctx.Ok(result.ToDto(), c)
        };
    }

    /// <summary>Query: counts what a backlog Index would add. Saves nothing to the catalogue (keeps a 10-minute preview hand-off in IndexPreviewHandoffs).</summary>
    public async Task<HttpResponseData> HandleBacklogPreview(
        IHandlerContext ctx,
        string podcastName,
        CancellationToken c)
    {
        var result = await podcastIndexService.PreviewBacklogAsync(podcastName, c);
        var indexStatus = result.Preview?.IndexStatus ?? IndexStatus.Unset;

        return result.Status switch
        {
            PodcastIndexStatus.Ok =>
                await ctx.Ok(new IndexPodcastBacklogPreviewResponse
                {
                    NewEpisodeCount = result.Preview!.NewEpisodeCount,
                    IgnoredEpisodeCount = result.Preview.IgnoredEpisodeCount,
                    PreviewExpiresUtc = result.Preview.HandoffExpiresUtc,
                    Message = result.Preview.HandoffExpiresUtc.HasValue
                        ? IndexPodcastBacklogPreviewResponse.FreshnessNote
                        : null
                }, c),
            PodcastIndexStatus.NotFound =>
                await ctx.NotFound(new IndexPodcastResponse { IndexStatus = indexStatus }, c),
            PodcastIndexStatus.BadRequest =>
                await ctx.BadRequest(new IndexPodcastResponse { IndexStatus = indexStatus }, c),
            PodcastIndexStatus.TimedOut =>
                await ctx.Json(HttpStatusCode.GatewayTimeout, new CatalogueIndexRejection
                {
                    Reason = CatalogueIndexRejection.TimedOut,
                    Message = CatalogueIndexRejection.BacklogPreviewTimedOutMessage
                }, c),
            _ => await LogAndFail(ctx, c)
        };
    }

    private async Task<HttpResponseData> Respond(
        IHandlerContext ctx,
        Func<Task<PodcastIndexResult>> index,
        string timedOutMessage,
        CancellationToken c)
    {
        var result = await index();

        return result.Status switch
        {
            PodcastIndexStatus.Ok =>
                await ctx.Ok(ToResponse(result), c),
            PodcastIndexStatus.NotFound =>
                await ctx.NotFound(ToResponse(result), c),
            PodcastIndexStatus.BadRequest =>
                await ctx.BadRequest(ToResponse(result), c),
            PodcastIndexStatus.AlreadyRunning =>
                await ctx.Conflict(new CatalogueIndexRejection
                {
                    Reason = CatalogueIndexRejection.IndexingInProgress,
                    Message = CatalogueIndexRejection.IndexingInProgressMessage
                }, c),
            PodcastIndexStatus.PreviewExpired =>
                await ctx.Conflict(new CatalogueIndexRejection
                {
                    Reason = CatalogueIndexRejection.PreviewExpired,
                    Message = CatalogueIndexRejection.PreviewExpiredMessage
                }, c),
            PodcastIndexStatus.TimedOut =>
                await ctx.Json(HttpStatusCode.GatewayTimeout, new CatalogueIndexRejection
                {
                    Reason = CatalogueIndexRejection.TimedOut,
                    Message = timedOutMessage
                }, c),
            PodcastIndexStatus.Failed =>
                await ctx.InternalError(ApiErrorResponse.Failure("Unable to index podcast"), c),
            _ => await LogAndFail(ctx, c)
        };
    }

    private static IndexPodcastResponse ToResponse(PodcastIndexResult result)
    {
        var indexed = result.SearchIndexer?.ToDto() ?? SearchIndexerState.Unknown;
        return result.IndexResponse!.ToDto(indexed);
    }

    private async Task<HttpResponseData> LogAndFail(IHandlerContext ctx, CancellationToken c)
    {
        logger.LogError("Podcast index failed with unexpected status.");
        return await ctx.InternalError(ApiErrorResponse.Failure("Unable to index podcast"), c);
    }
}
