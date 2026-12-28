using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Api.Configuration;
using Api.Factories;
using Api.Handlers.XPostOrder;
using Azure.Diagnostics;

namespace Api.Controllers;

/// <summary>
/// The curator's X posting order (#1990). Admin-only, like the other routes that steer paid X posting
/// (publish, discovery schedule): the order decides which items spend the daily X budget.
/// </summary>
public class XPostOrderController(
    IGetXPostOrderHandler getXPostOrderHandler,
    IPutXPostOrderHandler putXPostOrderHandler,
    IGetXPostQueueHandler getXPostQueueHandler,
    IClientPrincipalFactory clientPrincipalFactory,
    ILogger<XPostOrderController> logger,
    IOptions<HostingOptions> hostingOptions,
    IMemoryProbeOrchestrator memoryProbeOrchestrator)
    : MemoryProbedHttpBaseClass(clientPrincipalFactory, hostingOptions, memoryProbeOrchestrator, logger)
{
    private const string Route = "x-post-order";
    private const string QueueRoute = "x-post-queue";

    /// <summary>The eligible items in default order (#2034). Admin-only, like the order itself.</summary>
    [Function("XPostQueueGet")]
    public Task<HttpResponseData> GetQueue(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = QueueRoute)]
        HttpRequestData req,
        FunctionContext _,
        CancellationToken ct) =>
        HandleRequest(
            req,
            ["admin"],
            getXPostQueueHandler.Handle,
            Unauthorised,
            ct);

    [Function("XPostOrderGet")]
    public Task<HttpResponseData> Get(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = Route)]
        HttpRequestData req,
        FunctionContext _,
        CancellationToken ct) =>
        HandleRequest(
            req,
            ["admin"],
            getXPostOrderHandler.Handle,
            Unauthorised,
            ct);

    [Function("XPostOrderPut")]
    public Task<HttpResponseData> Put(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = Route)]
        HttpRequestData req,
        FunctionContext _,
        [FromBody] Dtos.XPostOrderUpdateRequest body,
        CancellationToken ct) =>
        HandleRequest(
            req,
            ["admin"],
            body,
            putXPostOrderHandler.Handle,
            Unauthorised,
            ct);
}
