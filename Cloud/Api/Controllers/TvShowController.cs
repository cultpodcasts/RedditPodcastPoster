using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Api.Configuration;
using Api;
using Api.Dtos.Extensions;
using Api.Factories;
using Api.Handlers.TvShows;
using Api.Handlers.Catalogue;
using Api.Models;
using Azure.Diagnostics;

namespace Api.Controllers;

public class TvShowController(
    IGetTvShowHandler getTvShowHandler,
    IPostTvShowHandler postTvShowHandler,
    ICatalogueRenameHandler catalogueRenameHandler,
    ICatalogueIndexHandler catalogueIndexHandler,
    Api.Handlers.News.IPostTvShowNewsShowMoveHandler postTvShowNewsShowMoveHandler,
    IClientPrincipalFactory clientPrincipalFactory,
    ILogger<TvShowController> logger,
    IOptions<HostingOptions> hostingOptions,
    IMemoryProbeOrchestrator memoryProbeOrchestrator)
    : MemoryProbedHttpBaseClass(clientPrincipalFactory, hostingOptions, memoryProbeOrchestrator, logger)
{
    [Function("TvShowGet")]
    public Task<HttpResponseData> Get(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "tvshow/{tvShowIdentifier}")]
        HttpRequestData req,
        string tvShowIdentifier,
        CancellationToken ct) =>
        HandleMcpReadRequest(req, "curate", tvShowIdentifier, getTvShowHandler.Handle, Unauthorised, ct);

    // Rare fallback: App Service decodes %2F to '/' (Azure/azure-functions-host#9290; same as PodcastGetSlash).
    [Function("TvShowGetSlash")]
    public Task<HttpResponseData> GetSlash(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "tvshow/{*tvShowIdentifier}")]
        HttpRequestData req,
        string tvShowIdentifier,
        CancellationToken ct) =>
        Get(req, tvShowIdentifier, ct);

    [Function("TvShowPatch")]
    public Task<HttpResponseData> Patch(
        [HttpTrigger(AuthorizationLevel.Anonymous, "patch", Route = "tvshow/{tvShowId:guid}")]
        HttpRequestData req,
        Guid tvShowId,
        [FromBody] Dtos.TvShowChangeRequest change,
        CancellationToken ct) =>
        HandleRequest(
            req,
            ["curate"],
            new TvShowChangeRequestWrapper(tvShowId, change.ToModel()),
            postTvShowHandler.Handle,
            Unauthorised,
            ct);

    /// <summary>Rename, like <c>PodcastRename</c>: admin only; records a redirect and propagates the new name.</summary>
    [Function("TvShowRename")]
    public Task<HttpResponseData> Rename(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "tvshow/name/{tvShowIdentifier}")]
        HttpRequestData req,
        string tvShowIdentifier,
        [FromBody] Dtos.CatalogueRenameRequest rename,
        CancellationToken ct) =>
        HandleRequest(
            req,
            ["admin"],
            new CatalogueRenameCommand(tvShowIdentifier, rename.NewName),
            catalogueRenameHandler.HandleTvShow,
            Unauthorised,
            ct);

    /// <summary>Rename when the old name contains <c>/</c> (App Service %2F decode; see TvShowGetSlash).</summary>
    [Function("TvShowRenameSlash")]
    public Task<HttpResponseData> RenameSlash(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "tvshow/name/{*tvShowIdentifier}")]
        HttpRequestData req,
        string tvShowIdentifier,
        [FromBody] Dtos.CatalogueRenameRequest rename,
        CancellationToken ct) =>
        Rename(req, tvShowIdentifier, rename, ct);

    /// <summary>
    /// Index now, like <c>PodcastIndex</c>: curate only. The identifier is the guid or the (unique) name. Runs the hourly
    /// indexer's pass for this one parent and pushes what it saved to search.
    /// </summary>
    [Function("TvShowIndex")]
    public Task<HttpResponseData> Index(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "tvshow/index/{tvShowIdentifier}")]
        HttpRequestData req,
        string tvShowIdentifier,
        CancellationToken ct) =>
        HandleRequest(req, ["curate"], tvShowIdentifier, catalogueIndexHandler.HandleTvShow, Unauthorised, ct);

    /// <summary>Index when the name contains <c>/</c> (App Service %2F decode; see TvShowGetSlash).</summary>
    [Function("TvShowIndexSlash")]
    public Task<HttpResponseData> IndexSlash(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "tvshow/index/{*tvShowIdentifier}")]
        HttpRequestData req,
        string tvShowIdentifier,
        CancellationToken ct) =>
        Index(req, tvShowIdentifier, ct);

    /// <summary>
    /// Migrates this TV show and its TV episodes into a news show and news reports (Panorama path, #1644): curate.
    /// Body: <c>newsOrganisationId</c> (required), optional <c>newsShowName</c> (default: the TV show's name).
    /// Playable GUIDs are preserved and the search content kind becomes NewsReport.
    /// </summary>
    [Function("TvShowMoveToNewsShow")]
    public Task<HttpResponseData> MoveToNewsShow(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "tvshow/{tvShowId:guid}/newsshow")]
        HttpRequestData req,
        Guid tvShowId,
        [FromBody] Dtos.TvShowNewsShowMoveRequest? request,
        CancellationToken ct) =>
        HandleRequest(
            req,
            ["curate"],
            request.ToCommand(tvShowId),
            postTvShowNewsShowMoveHandler.Handle,
            Unauthorised,
            ct);
}
