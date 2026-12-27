using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Api.Configuration;
using Api;
using Api.Dtos;
using Api.Dtos.Extensions;
using Api.Factories;
using Api.Handlers.Episodes;
using Api.Handlers.Podcasts;
using Api.Middleware;
using Api.Models;
using Api.Services.Podcasts;
using Azure.Diagnostics;

namespace Api.Controllers;

public class PodcastController(
    IGetPodcastHandler getPodcastHandler,
    IPostPodcastHandler postPodcastHandler,
    IPostPodcastKindTransferHandler postPodcastKindTransferHandler,
    IGetPodcastKindTransferStatusHandler getPodcastKindTransferStatusHandler,
    IGetPodcastMergePreviewHandler getPodcastMergePreviewHandler,
    IGetPodcastMergeStatusHandler getPodcastMergeStatusHandler,
    IIndexPodcastHandler indexPodcastHandler,
    IRenamePodcastHandler renamePodcastHandler,
    IPostPodcastNewsMoveHandler postPodcastNewsMoveHandler,
    IPostPodcastKindTransferPreviewHandler kindPreviewHandler,
    IClientPrincipalFactory clientPrincipalFactory,
    ILogger<PodcastController> logger,
    IOptions<HostingOptions> hostingOptions,
    IMemoryProbeOrchestrator memoryProbeOrchestrator
) : MemoryProbedHttpBaseClass(clientPrincipalFactory, hostingOptions, memoryProbeOrchestrator, logger)
{
    /// <summary>Permission required for the backlog Index and its preview (admin, not curate).</summary>
    public const string BacklogIndexRole = "admin";

    [Function("PodcastRename")]
    public Task<HttpResponseData> Rename(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "podcast/name/{podcastName}")]
        HttpRequestData req,
        string podcastName,
        [FromBody]
        Dtos.PodcastRenameRequest newPodcastName,
        CancellationToken ct
    ) => HandleRequest(
            req,
            ["admin"],
            new PodcastRenameCommand(
                PodcastRouteNameNormalizer.Normalize(podcastName),
                newPodcastName.NewPodcastName),
            renamePodcastHandler.Handle,
            Unauthorised,
            ct
        );

    [Function("PodcastIndex")]
    public Task<HttpResponseData> Index(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "podcast/index/{podcastName}")]
        HttpRequestData req,
        string podcastName,
        CancellationToken ct
    ) => HandleRequest(
            req,
            ["curate"],
            PodcastRouteNameNormalizer.Normalize(podcastName),
            indexPodcastHandler.Handle,
            Unauthorised,
            ct);

    /// <summary>
    /// Admin-only cold-start / backlog index: uses the far-past <c>ReleasedSince</c> floor so providers walk essentially the full catalogue.
    /// Default hub Index stays on <see cref="Index"/> (curator). Admin only because a full walk is expensive in provider quota
    /// and writes the whole back catalogue (cultpodcasts/RedditPodcastPoster#1433).
    /// </summary>
    [Function("PodcastIndexBacklog")]
    public Task<HttpResponseData> IndexBacklog(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "podcast/index/{podcastName}/backlog")]
        HttpRequestData req,
        string podcastName,
        CancellationToken ct
    ) => HandleRequest(
            req,
            [BacklogIndexRole],
            async (ctx, token) =>
            {
                // The body is optional (no body, empty, {} or no Content-Type all mean RequirePreview=false), so it is
                // read here rather than through [FromBody], and only after the caller has been authorised (#1656).
                var body = await IndexPodcastBacklogRequestReader.ReadAsync(req.Body, token);
                if (!body.IsValid)
                {
                    return await ctx.BadRequest(
                        ApiErrorResponse.Failure(FunctionInputBindingFailure.DefaultMessage), token);
                }

                return await indexPodcastHandler.HandleBacklog(
                    ctx,
                    new PodcastBacklogIndexRequest(
                        PodcastRouteNameNormalizer.Normalize(podcastName),
                        body.Request.RequirePreview),
                    token);
            },
            Unauthorised,
            ct);

    /// <summary>
    /// Admin-only dry run of <see cref="IndexBacklog"/>: counts the episodes it would add (short-episode and elimination
    /// rules applied) without saving anything, so the admin can confirm first. A query, so GET (cultpodcasts/RedditPodcastPoster#1433).
    /// </summary>
    [Function("PodcastIndexBacklogPreview")]
    public Task<HttpResponseData> PreviewIndexBacklog(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "podcast/index/{podcastName}/backlog/preview")]
        HttpRequestData req,
        string podcastName,
        CancellationToken ct
    ) => HandleRequest(
            req,
            [BacklogIndexRole],
            PodcastRouteNameNormalizer.Normalize(podcastName),
            indexPodcastHandler.HandleBacklogPreview,
            Unauthorised,
            ct);

    /// <summary>
    /// Admin-only query (#1668): the status of the podcast's backlog-confirm job (progress, Failed reason). The confirm
    /// <see cref="IndexBacklog"/> only accepts (202) and runs in the background; the client polls this.
    /// </summary>
    [Function("PodcastIndexBacklogStatus")]
    public Task<HttpResponseData> GetIndexBacklogStatus(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "podcast/index/{podcastName}/backlog/status")]
        HttpRequestData req,
        string podcastName,
        CancellationToken ct
    ) => HandleRequest(
            req,
            [BacklogIndexRole],
            PodcastRouteNameNormalizer.Normalize(podcastName),
            indexPodcastHandler.HandleBacklogStatus,
            Unauthorised,
            ct);

    [Function("PodcastGet")]
    public Task<HttpResponseData> GetByIdentifier(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "podcast/{podcastIdentifier}")]
        HttpRequestData req,
        string podcastIdentifier,
        CancellationToken ct
    )
    {
        var resolution = PodcastGetRouteResolver.ForSingleSegment(podcastIdentifier);
        return HandleRequest(
            req,
            ["curate"],
            resolution.HandlerRequest,
            getPodcastHandler.Handle,
            Unauthorised,
            ct);
    }

    [Function("PodcastGetWithEpisodeId")]
    public Task<HttpResponseData> GetWithEpisodeId(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "podcast/{podcastName}/{episodeId:guid}")]
        HttpRequestData req,
        string podcastName,
        Guid episodeId,
        CancellationToken ct
    )
    {
        var resolution = PodcastGetRouteResolver.ForNameAndEpisodeId(podcastName, episodeId);
        return HandleRequest(
            req,
            ["curate"],
            resolution.HandlerRequest,
            getPodcastHandler.Handle,
            Unauthorised,
            ct);
    }

    // Rare fallback: App Service decodes %2F to '/', so names with '/' become
    // extra segments and miss the routes above (Azure/azure-functions-host#9290).
    // Also stops Guid-bind 500s when a split name wrongly hits PodcastGetWithEpisodeId.
    // Prod often selects this catch-all for podcast/{guid}/{episodeGuid} as well.
    [Function("PodcastGetSlash")]
    public Task<HttpResponseData> GetByIdentifierCatchAll(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "podcast/{*podcastIdentifier}")]
        HttpRequestData req,
        string podcastIdentifier,
        CancellationToken ct
    )
    {
        var resolution = PodcastGetRouteResolver.ForCatchAll(podcastIdentifier);
        if (resolution.ContinuesAs == PodcastGetContinuation.IndexBacklogPreview)
        {
            // Typed PodcastIndexBacklogPreview lost to this catch-all (App Insights #1629).
            return PreviewIndexBacklog(req, resolution.HandlerRequest.PodcastName!, ct);
        }

        if (resolution.ContinuesAs == PodcastGetContinuation.IndexBacklogStatus)
        {
            return GetIndexBacklogStatus(req, resolution.HandlerRequest.PodcastName!, ct);
        }

        if (resolution.ContinuesAs == PodcastGetContinuation.MergePreview)
        {
            // Typed PodcastMergePreview sorts after this catch-all (#2067). Same admin gate as that route.
            return HandleRequest(req, [PodcastMergeController.PreviewRole], resolution.HandlerRequest.PodcastId!.Value,
                getPodcastMergePreviewHandler.Handle, Unauthorised, ct);
        }

        if (resolution.ContinuesAs == PodcastGetContinuation.MergeStatus)
        {
            // Typed PodcastMergeStatus sorts after this catch-all (#1921). Same admin gate as that route.
            return HandleRequest(req, [PodcastMergeController.PreviewRole], resolution.MergeStatusQuery!,
                getPodcastMergeStatusHandler.Handle, Unauthorised, ct);
        }

        if (resolution.ContinuesAs == PodcastGetContinuation.KindTransferStatus)
        {
            return GetKindTransferStatus(req, resolution.HandlerRequest.PodcastId!.Value, ct);
        }

        if (resolution.ContinuesAs == PodcastGetContinuation.GetWithEpisodeId)
        {
            return GetWithEpisodeId(
                req,
                resolution.EpisodeRoutePodcastSegment!,
                resolution.EpisodeRouteEpisodeId!.Value,
                ct);
        }

        return GetByIdentifier(req, podcastIdentifier, ct);
    }

    [Function("PodcastKindTransfer")]
    public Task<HttpResponseData> TransferKind(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "podcast/{podcastId:guid}/kind")]
        HttpRequestData req,
        Guid podcastId,
        [FromBody] Dtos.PodcastKindTransferRequest request,
        CancellationToken ct
    ) => HandleRequest(
            req,
            ["curate"],
            new PodcastKindTransferCommand(podcastId, request.ToModel()),
            postPodcastKindTransferHandler.Handle,
            Unauthorised,
            ct);

    [Function("PodcastKindTransferStatus")]
    public Task<HttpResponseData> GetKindTransferStatus(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "podcast/{podcastId:guid}/kind")]
        HttpRequestData req,
        Guid podcastId,
        CancellationToken ct
    ) => HandleRequest(req, ["curate"], podcastId, getPodcastKindTransferStatusHandler.Handle, Unauthorised, ct);

    /// <summary>
    /// Moves only the listed episodes of the podcast to one news organisation as news reports (same ids). Body:
    /// <c>episodeIds</c> plus <c>newsOrganisationId</c> or <c>newsOrganisationName</c>, optional
    /// <c>createOrganisation</c> + <c>publisher</c>. The organisation is created or resolved once. The podcast, its
    /// other episodes and its show ids are kept; this is not a kind transfer (docs/move-to-news.md).
    /// </summary>
    [Function("PodcastEpisodesMoveToNews")]
    public Task<HttpResponseData> MoveEpisodesToNews(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "podcast/{podcastId:guid}/news")]
        HttpRequestData req,
        Guid podcastId,
        [FromBody] Dtos.PodcastNewsMoveRequest? request,
        CancellationToken ct
    ) => HandleRequest(
            req,
            ["curate"],
            request.ToCommand(podcastId),
            postPodcastNewsMoveHandler.Handle,
            Unauthorised,
            ct);

    [Function("PodcastPatch")]
    public Task<HttpResponseData> Patch(
        [HttpTrigger(AuthorizationLevel.Anonymous, "patch", Route = "podcast/{podcastId:guid}")]
        HttpRequestData req,
        Guid podcastId,
        [FromBody] Dtos.PodcastChangeRequest podcastChangeRequest,
        CancellationToken ct
    ) => HandleRequest(
            req,
            ["curate"],
            new PodcastChangeRequestWrapper(podcastId, podcastChangeRequest.ToModel(), true),
            postPodcastHandler.Handle,
            Unauthorised,
            ct);

    /// <summary>Look-only trial run of <see cref="TransferKind"/> (#2167); changes nothing.</summary>
    [Function("PodcastKindTransferPreview")]
    public Task<HttpResponseData> PreviewTransferKind(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "podcast/{podcastId:guid}/kind/preview")]
        HttpRequestData req,
        Guid podcastId,
        [FromBody] Dtos.PodcastKindTransferRequest request,
        CancellationToken ct) =>
        HandleRequest(req, ["curate", "read:mcp"], new PodcastKindTransferCommand(podcastId, request.ToModel()), kindPreviewHandler.Handle, Unauthorised, ct);
}
