using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Api.Configuration;
using Api.Factories;
using Api.Handlers.Podcasts;
using Azure.Diagnostics;

namespace Api.Controllers;

/// <summary>Merging one podcast into another (#1921). Admin only. So far the read-only preview (#2036).</summary>
public class PodcastMergeController(
    IGetPodcastMergePreviewHandler previewHandler,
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
}
