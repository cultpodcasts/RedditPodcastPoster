using Api.Configuration;
using Api.Factories;
using Api.Handlers.EliminationTerms;
using Azure.Diagnostics;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Api.Controllers;

/// <summary>
/// Admin-managed elimination terms (#1975): list and match count (queries), add and remove (commands, empty 202). Docs:
/// docs/elimination-terms.md. All routes need <c>admin</c>; the list GET also takes the MCP read callers.
/// </summary>
public class EliminationTermsController(
    IGetEliminationTermsHandler getHandler,
    IPostEliminationTermHandler postHandler,
    IDeleteEliminationTermHandler deleteHandler,
    IGetEliminationTermMatchesHandler matchesHandler,
    IPostEliminationTermPreviewHandler postPreviewHandler,
    IPostEliminationTermDeletePreviewHandler deletePreviewHandler,
    IClientPrincipalFactory clientPrincipalFactory,
    ILogger<EliminationTermsController> logger,
    IOptions<HostingOptions> hostingOptions,
    IMemoryProbeOrchestrator memoryProbeOrchestrator)
    : MemoryProbedHttpBaseClass(clientPrincipalFactory, hostingOptions, memoryProbeOrchestrator, logger)
{
    private const string CollectionRoute = "elimination-terms";
    private const string ItemRoute = "elimination-terms/{term}";

    [Function("EliminationTermsGet")]
    public Task<HttpResponseData> Get(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = CollectionRoute)]
        HttpRequestData req,
        FunctionContext _,
        CancellationToken ct) =>
        HandleMcpReadRequest(req, "admin", getHandler.Handle, Unauthorised, ct);

    /// <summary>Admin only: it reads every stored item, so it is not open to the MCP read callers.</summary>
    [Function("EliminationTermMatchesGet")]
    public Task<HttpResponseData> GetMatches(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = ItemRoute + "/matches")]
        HttpRequestData req,
        string term,
        FunctionContext _,
        CancellationToken ct) =>
        HandleRequest(req, ["admin"], term, matchesHandler.Handle, Unauthorised, ct);

    [Function("EliminationTermsPost")]
    public Task<HttpResponseData> Post(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = CollectionRoute)]
        HttpRequestData req,
        FunctionContext _,
        [FromBody] Dtos.AddEliminationTermRequest body,
        CancellationToken ct) =>
        HandleRequest(req, ["admin"], body, postHandler.Handle, Unauthorised, ct);

    /// <summary>
    /// Query: what the add would do. A trial run for the agent tools (#2167), so it takes the read permission; the
    /// list is admin-managed, so a curator without <c>admin</c> is not let in.
    /// </summary>
    [Function("EliminationTermsPostPreview")]
    public Task<HttpResponseData> PreviewPost(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = CollectionRoute + "/preview")]
        HttpRequestData req,
        FunctionContext _,
        [FromBody] Dtos.AddEliminationTermRequest body,
        CancellationToken ct) =>
        HandleRequest(req, ["admin", "read:mcp"], body, postPreviewHandler.Handle, Unauthorised, ct);

    /// <summary>Query: what the removal would do.</summary>
    [Function("EliminationTermsDeletePreview")]
    public Task<HttpResponseData> PreviewDelete(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = ItemRoute + "/delete-preview")]
        HttpRequestData req,
        string term,
        FunctionContext _,
        CancellationToken ct) =>
        HandleRequest(req, ["admin", "read:mcp"], term, deletePreviewHandler.Handle, Unauthorised, ct);

    [Function("EliminationTermsDelete")]
    public Task<HttpResponseData> Delete(
        [HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = ItemRoute)]
        HttpRequestData req,
        string term,
        FunctionContext _,
        CancellationToken ct) =>
        HandleRequest(req, ["admin"], term, deleteHandler.Handle, Unauthorised, ct);
}
