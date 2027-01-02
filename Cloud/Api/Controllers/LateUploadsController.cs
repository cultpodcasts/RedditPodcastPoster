using Api.Configuration;
using Api.Dtos.Extensions;
using Api.Factories;
using Api.Handlers.LateUploads;
using Api.Models;
using Api.Services.Discovery;
using Azure.Diagnostics;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Api.Controllers;

/// <summary>Late uploads held for a person (#2308).</summary>
public class LateUploadsController(
    IGetLateUploadsHandler getLateUploadsHandler,
    IPostLateUploadDecideHandler postLateUploadDecideHandler,
    IClientPrincipalFactory clientPrincipalFactory,
    ILogger<LateUploadsController> logger,
    IOptions<HostingOptions> hostingOptions,
    IMemoryProbeOrchestrator memoryProbeOrchestrator)
    : MemoryProbedHttpBaseClass(clientPrincipalFactory, hostingOptions, memoryProbeOrchestrator, logger)
{
    protected override LogLevel RequestLineLevel => LogLevel.Debug;

    private const string Route = "LateUploads";

    /// <summary>Curators decide; supervisors approve a supervised curator's choice.</summary>
    private static readonly string[] Roles =
        [DiscoveryPermissions.Curate, DiscoveryPermissions.Supervise, DiscoveryPermissions.Admin];

    [Function("LateUploadsGet")]
    public Task<HttpResponseData> Get(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = Route)]
        HttpRequestData req,
        CancellationToken ct) =>
        HandleRequest(req, Roles, getLateUploadsHandler.Handle, Unauthorised, ct);

    [Function("LateUploadDecidePost")]
    public Task<HttpResponseData> Decide(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = Route + "/{holdId:guid}/decide")]
        HttpRequestData req,
        Guid holdId,
        [FromBody] Dtos.LateUploadDecideRequest body,
        CancellationToken ct) =>
        HandleRequest(
            req,
            Roles,
            new LateUploadDecideRoute(holdId, body.Choice?.ToModel(), body.EpisodeId),
            postLateUploadDecideHandler.Handle,
            Unauthorised,
            ct);
}
