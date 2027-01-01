using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Api.Configuration;
using Api.Factories;
using Api.Handlers.Proposals;
using Api.Services.Discovery;
using Azure.Diagnostics;

namespace Api.Controllers;

public class ProposalController(
    IPostProposalApplyHandler postProposalApplyHandler,
    IClientPrincipalFactory clientPrincipalFactory,
    ILogger<ProposalController> logger,
    IOptions<HostingOptions> hostingOptions,
    IMemoryProbeOrchestrator memoryProbeOrchestrator)
    : MemoryProbedHttpBaseClass(clientPrincipalFactory, hostingOptions, memoryProbeOrchestrator, logger)
{
    /// <summary>
    /// Command (cultpodcasts/Api#603): empty body, empty 202. Api-audience tokens only; the handler also refuses machine
    /// and supervised callers.
    /// </summary>
    [Function("ProposalApply")]
    public Task<HttpResponseData> Apply(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "proposal/{id:guid}/apply")]
        HttpRequestData req,
        Guid id,
        FunctionContext _,
        CancellationToken ct) =>
        HandleRequest(
            req,
            [DiscoveryPermissions.Supervise, DiscoveryPermissions.Admin],
            id,
            postProposalApplyHandler.Handle,
            Unauthorised,
            ct);
}
