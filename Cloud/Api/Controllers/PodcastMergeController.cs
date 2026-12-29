using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Api.Configuration;
using Api.Factories;
using Api.Handlers.Podcasts;
using Api.Models;
using FromBodyAttribute = Microsoft.Azure.Functions.Worker.Http.FromBodyAttribute;
using Azure.Diagnostics;

namespace Api.Controllers;

/// <summary>Merging one podcast into another (#1921). Admin only.</summary>
public class PodcastMergeController(
    IGetPodcastMergePreviewHandler previewHandler,
    IPostPodcastMergeHandler mergeHandler,
    IGetPodcastMergeStatusHandler statusHandler,
    IPostPodcastMergeUndoHandler undoHandler,
    IClientPrincipalFactory clientPrincipalFactory,
    ILogger<PodcastMergeController> logger,
    IOptions<HostingOptions> hostingOptions,
    IMemoryProbeOrchestrator memoryProbeOrchestrator)
    : MemoryProbedHttpBaseClass(clientPrincipalFactory, hostingOptions, memoryProbeOrchestrator, logger)
{
    /// <summary>Also the gate when the podcast catch-all serves the preview (#2067).</summary>
    internal const string PreviewRole = "admin";

    [Function("PodcastMergePreview")]
    public Task<HttpResponseData> Preview(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "podcast/{targetId:guid}/merge-preview")]
        HttpRequestData req,
        Guid targetId,
        CancellationToken ct) =>
        HandleRequest(
            req,
            [PreviewRole],
            targetId,
            previewHandler.Handle,
            Unauthorised,
            ct);

    [Function("PodcastMerge")]
    public Task<HttpResponseData> Merge(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "podcast/{targetId:guid}/merge")]
        HttpRequestData req,
        Guid targetId,
        [FromBody] Dtos.PodcastMergeRequest? request,
        CancellationToken ct) =>
        HandleRequest(
            req,
            [PreviewRole],
            new PodcastMergeCommand(targetId, request?.SourceId ?? Guid.Empty),
            mergeHandler.Handle,
            Unauthorised,
            ct);

    [Function("PodcastMergeUndo")]
    public Task<HttpResponseData> Undo(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "podcast/{targetId:guid}/merge/{mergeId:guid}/undo")]
        HttpRequestData req,
        Guid targetId,
        Guid mergeId,
        CancellationToken ct) =>
        HandleRequest(
            req,
            [PreviewRole],
            new PodcastMergeUndoCommand(targetId, mergeId),
            undoHandler.Handle,
            Unauthorised,
            ct);

    [Function("PodcastMergeStatus")]
    public Task<HttpResponseData> Status(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "podcast/{targetId:guid}/merge/{mergeId:guid}")]
        HttpRequestData req,
        Guid targetId,
        Guid mergeId,
        CancellationToken ct) =>
        HandleRequest(
            req,
            [PreviewRole],
            new PodcastMergeStatusQuery(targetId, mergeId),
            statusHandler.Handle,
            Unauthorised,
            ct);
}
