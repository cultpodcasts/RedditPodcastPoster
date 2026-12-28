using Api.Configuration;
using Api.Dtos.Extensions;
using Api.Factories;
using Api.Handlers.Catalogue;
using Api.Handlers.News;
using Api.Models;
using Azure.Diagnostics;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Api.Controllers;

public class NewsShowController(
    IPostNewsShowCreateHandler postNewsShowCreateHandler,
    IGetNewsShowHandler getNewsShowHandler,
    IPostNewsShowHandler postNewsShowHandler,
    ICatalogueRenameHandler catalogueRenameHandler,
    ICatalogueIndexHandler catalogueIndexHandler,
    IPostNewsReportNewsShowMoveHandler postNewsReportNewsShowMoveHandler,
    IPostNewsReportShowClearPreviewHandler postNewsReportShowClearPreviewHandler,
    IPostNewsShowCreatePreviewHandler postNewsShowCreatePreviewHandler,
    IPostNewsReportNewsShowMovePreviewHandler movePreviewHandler,
    IPostNewsShowChangePreviewHandler changePreviewHandler,
    IClientPrincipalFactory clientPrincipalFactory,
    ILogger<NewsShowController> logger,
    IOptions<HostingOptions> hostingOptions,
    IOptions<McpWriteOptions> mcpWriteOptions,
    IMemoryProbeOrchestrator memoryProbeOrchestrator)
    : MemoryProbedHttpBaseClass(clientPrincipalFactory, hostingOptions, memoryProbeOrchestrator, logger)
{
    [Function("NewsShowCreate")]
    public Task<HttpResponseData> Create(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "newsshow")]
        HttpRequestData req,
        [FromBody] Dtos.NewsShowCreateRequest request,
        CancellationToken ct) =>
        HandleRequest(
            req,
            ["curate"],
            // A missing body binds to null: an empty command is refused by the service as "name is required" (400).
            request?.ToModel() ?? new NewsShowCreateCommand(),
            postNewsShowCreateHandler.Handle,
            Unauthorised,
            ct);

    /// <summary>
    /// Look-only trial run of <see cref="Create"/> with the same body (cultpodcasts/Api#501): a query that changes
    /// nothing, so the agent read permission <c>read:mcp</c> is accepted here and not on the write route.
    /// </summary>
    [Function("NewsShowCreatePreview")]
    public Task<HttpResponseData> PreviewCreate(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "newsshow/preview")]
        HttpRequestData req,
        [FromBody] Dtos.NewsShowCreateRequest request,
        CancellationToken ct) =>
        HandleRequest(
            req,
            ["curate", "read:mcp"],
            request?.ToModel() ?? new NewsShowCreateCommand(),
            postNewsShowCreatePreviewHandler.Handle,
            Unauthorised,
            ct);

    [Function("NewsShowGet")]
    public Task<HttpResponseData> Get(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "newsshow/{newsShowIdentifier}")]
        HttpRequestData req,
        string newsShowIdentifier,
        CancellationToken ct) =>
        HandleMcpReadRequest(req, "curate", newsShowIdentifier, getNewsShowHandler.Handle, Unauthorised, ct);

    // Rare fallback: App Service decodes %2F to '/' (Azure/azure-functions-host#9290; same as NewsOrganisationGetSlash).
    [Function("NewsShowGetSlash")]
    public Task<HttpResponseData> GetSlash(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "newsshow/{*newsShowIdentifier}")]
        HttpRequestData req,
        string newsShowIdentifier,
        CancellationToken ct) =>
        Get(req, newsShowIdentifier, ct);

    [Function("NewsShowPatch")]
    public Task<HttpResponseData> Patch(
        [HttpTrigger(AuthorizationLevel.Anonymous, "patch", Route = "newsshow/{newsShowId:guid}")]
        HttpRequestData req,
        Guid newsShowId,
        [FromBody] Dtos.NewsShowChangeRequest change,
        CancellationToken ct) =>
        HandleRequest(
            req,
            ["curate"],
            new NewsShowChangeRequestWrapper(newsShowId, change.ToModel()),
            postNewsShowHandler.Handle,
            Unauthorised,
            ct);

    /// <summary>
    /// Rename, like <c>TvShowRename</c>: admin only. A command: it records the <c>newsshow/{old}</c> redirect, copies
    /// the name onto the show's reports and returns the search-index run-state, never the news show (GET it after).
    /// </summary>
    [Function("NewsShowRename")]
    public Task<HttpResponseData> Rename(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "newsshow/name/{newsShowIdentifier}")]
        HttpRequestData req,
        string newsShowIdentifier,
        [FromBody] Dtos.CatalogueRenameRequest rename,
        CancellationToken ct) =>
        HandleRequest(
            req,
            ["admin"],
            new CatalogueRenameCommand(newsShowIdentifier, rename.NewName),
            catalogueRenameHandler.HandleNewsShow,
            Unauthorised,
            ct);

    /// <summary>Rename when the old name contains <c>/</c> (App Service %2F decode; see NewsShowGetSlash).</summary>
    [Function("NewsShowRenameSlash")]
    public Task<HttpResponseData> RenameSlash(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "newsshow/name/{*newsShowIdentifier}")]
        HttpRequestData req,
        string newsShowIdentifier,
        [FromBody] Dtos.CatalogueRenameRequest rename,
        CancellationToken ct) =>
        Rename(req, newsShowIdentifier, rename, ct);

    /// <summary>
    /// Index now, like <c>NewsOrganisationIndex</c>: curate only. The identifier is the guid or the (unique) name.
    /// Runs the hourly indexer's pass for this one news show and pushes what it saved to search.
    /// </summary>
    [Function("NewsShowIndex")]
    public Task<HttpResponseData> Index(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "newsshow/index/{newsShowIdentifier}")]
        HttpRequestData req,
        string newsShowIdentifier,
        CancellationToken ct) =>
        HandleRequest(req, ["curate"], newsShowIdentifier, catalogueIndexHandler.HandleNewsShow, Unauthorised, ct);

    /// <summary>Index when the name contains <c>/</c> (App Service %2F decode; see NewsShowGetSlash).</summary>
    [Function("NewsShowIndexSlash")]
    public Task<HttpResponseData> IndexSlash(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "newsshow/index/{*newsShowIdentifier}")]
        HttpRequestData req,
        string newsShowIdentifier,
        CancellationToken ct) =>
        Index(req, newsShowIdentifier, ct);

    /// <summary>
    /// Moves news reports onto this news show, keeping their ids (#1644): curate, like the other report moves.
    /// Body: <c>reportIds</c> (1-500). Reports already in the show's organisation are a field patch; reports from
    /// another organisation move organisations first, then attach to the show.
    /// </summary>
    [Function("NewsShowReportsMove")]
    public Task<HttpResponseData> MoveReports(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "newsshow/{newsShowId:guid}/reports/move")]
        HttpRequestData req,
        Guid newsShowId,
        [FromBody] Dtos.NewsReportNewsShowMoveRequest? request,
        CancellationToken ct) =>
        HandleRequest(
            req,
            ["curate"],
            request.ToCommand(newsShowId),
            postNewsReportNewsShowMoveHandler.Handle,
            Unauthorised,
            ct);

    /// <summary>
    /// Clears the news show on news reports (moves them back to the desk, keeping their ids and restoring
    /// the owning organisation's projection, #1644): curate, or an agent's write through the api Worker (#2200).
    /// </summary>
    [Function("NewsShowReportsClear")]
    public Task<HttpResponseData> ClearReports(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "newsshow/reports/clear")]
        HttpRequestData req,
        [FromBody] Dtos.NewsReportNewsShowMoveRequest? request,
        CancellationToken ct) =>
        HandleMcpWriteRequest(
            req,
            "curate",
            mcpWriteOptions.Value?.Proof,
            request.ToClearCommand(),
            postNewsReportNewsShowMoveHandler.Handle,
            Unauthorised,
            ct);

    /// <summary>
    /// Look-only trial run of <see cref="ClearReports"/> with the same body (cultpodcasts/Api#412 D2): a query that
    /// changes nothing, so the agent read permission <c>read:mcp</c> is accepted here and not on the write route.
    /// </summary>
    [Function("NewsShowReportsClearPreview")]
    public Task<HttpResponseData> PreviewClearReports(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "newsshow/reports/clear/preview")]
        HttpRequestData req,
        [FromBody] Dtos.NewsReportNewsShowMoveRequest? request,
        CancellationToken ct) =>
        HandleRequest(
            req,
            ["curate", "read:mcp"],
            request.ToClearCommand(),
            postNewsReportShowClearPreviewHandler.Handle,
            Unauthorised,
            ct);

    /// <summary>Look-only trial run of <see cref="MoveReports"/> (#2167); changes nothing.</summary>
    [Function("NewsShowReportsMovePreview")]
    public Task<HttpResponseData> PreviewMoveReports(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "newsshow/{newsShowId:guid}/reports/move/preview")]
        HttpRequestData req,
        Guid newsShowId,
        [FromBody] Dtos.NewsReportNewsShowMoveRequest? request,
        CancellationToken ct) =>
        HandleRequest(req, ["curate", "read:mcp"], request.ToCommand(newsShowId), movePreviewHandler.Handle, Unauthorised, ct);

    /// <summary>Look-only trial run of the news show PATCH (#2167); changes nothing.</summary>
    [Function("NewsShowPatchPreview")]
    public Task<HttpResponseData> PreviewPatch(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "newsshow/{newsShowId:guid}/preview")]
        HttpRequestData req,
        Guid newsShowId,
        [FromBody] Dtos.NewsShowChangeRequest request,
        CancellationToken ct) =>
        HandleRequest(
            req,
            ["curate", "read:mcp"],
            new NewsShowChangeRequestWrapper(newsShowId, request.ToModel()),
            changePreviewHandler.Handle,
            Unauthorised,
            ct);
}
