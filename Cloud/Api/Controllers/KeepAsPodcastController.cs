using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Api.Configuration;
using Api.Factories;
using Api.Handlers.Episodes;
using Api.Models;
using Azure.Diagnostics;

namespace Api.Controllers;

/// <summary>The curator's "keep as podcast" answer on an episode (#2195). Both routes answer an empty 202.</summary>
public class KeepAsPodcastController(
    IKeepAsPodcastHandler handler,
    IClientPrincipalFactory clientPrincipalFactory,
    ILogger<KeepAsPodcastController> logger,
    IOptions<HostingOptions> hostingOptions,
    IMemoryProbeOrchestrator memoryProbeOrchestrator)
    : MemoryProbedHttpBaseClass(clientPrincipalFactory, hostingOptions, memoryProbeOrchestrator, logger)
{
    private const string Route = "episode/{podcastId:guid}/{episodeId:guid}/keep-as-podcast";

    [Function("EpisodeKeepAsPodcastPut")]
    public Task<HttpResponseData> Set(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = Route)]
        HttpRequestData req,
        Guid podcastId,
        Guid episodeId,
        CancellationToken ct) =>
        Send(req, new KeepAsPodcastCommand(podcastId, episodeId, true), ct);

    [Function("EpisodeKeepAsPodcastDelete")]
    public Task<HttpResponseData> Clear(
        [HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = Route)]
        HttpRequestData req,
        Guid podcastId,
        Guid episodeId,
        CancellationToken ct) =>
        Send(req, new KeepAsPodcastCommand(podcastId, episodeId, false), ct);

    private Task<HttpResponseData> Send(HttpRequestData req, KeepAsPodcastCommand command, CancellationToken ct) =>
        HandleRequest(req, ["curate"], command, handler.Handle, Unauthorised, ct);
}
