using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Api.Configuration;
using Api;
using Api.Dtos;
using Api.Dtos.Extensions;
using Api.Models;
using Api.Factories;
using Api.Handlers.Discovery;
using Api.Services.Discovery;
using Azure.Diagnostics;

namespace Api.Controllers;

public class DiscoveryCurationController(
    IGetDiscoveryCurationHandler getDiscoveryCurationHandler,
    IPostDiscoveryCurationHandler postDiscoveryCurationHandler,
    IPostDiscoverySubmitOutcomeHandler postDiscoverySubmitOutcomeHandler,
    IPostDiscoveryChannelBanHandler postDiscoveryChannelBanHandler,
    IGetDiscoveryIdentityHoldsHandler getDiscoveryIdentityHoldsHandler,
    IPostDiscoveryIdentityHoldResolveHandler postDiscoveryIdentityHoldResolveHandler,
    IPostDiscoveryIdentityHoldDismissHandler postDiscoveryIdentityHoldDismissHandler,
    IGetDiscoveryFilmCandidatesHandler getDiscoveryFilmCandidatesHandler,
    IClientPrincipalFactory clientPrincipalFactory,
    ILogger<DiscoveryCurationController> logger,
    IOptions<HostingOptions> hostingOptions,
    IMemoryProbeOrchestrator memoryProbeOrchestrator)
    : SupervisedDiscoveryHttpFunction(clientPrincipalFactory, hostingOptions, memoryProbeOrchestrator, logger)
{
    protected override LogLevel RequestLineLevel => LogLevel.Debug;

    private const string? Route = "DiscoveryCuration";

    [Function("DiscoveryCurationGet")]
    public Task<HttpResponseData> Get(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = Route)]
        HttpRequestData req,
        FunctionContext _,
        CancellationToken ct) =>
        HandleSupervisedDiscoveryRequest(
            req,
            ["curate"],
            getDiscoveryCurationHandler.Handle,
            Unauthorised,
            ct);

    [Function("DiscoveryCurationPost")]
    public Task<HttpResponseData> Post(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = Route)]
        HttpRequestData req,
        FunctionContext _,
        [FromBody] Dtos.DiscoverySubmitRequest discoverySubmitRequest,
        CancellationToken ct) =>
        HandleSupervisedDiscoveryRequest(
            req,
            [DiscoveryPermissions.Curate, DiscoveryPermissions.CurateSupervised],
            discoverySubmitRequest.ToModel(),
            postDiscoveryCurationHandler.Handle,
            postDiscoveryCurationHandler.HandleFromMcpSignIn,
            Unauthorised,
            ct);

    [Function("DiscoveryCurationSubmitOutcome")]
    public Task<HttpResponseData> SubmitOutcome(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "DiscoveryCuration/submit-outcome")]
        HttpRequestData req,
        FunctionContext _,
        [FromBody] Dtos.DiscoverySubmitOutcomeRequest body,
        CancellationToken ct) =>
        HandleRequest(
            req,
            ["curate"],
            body.ToModel(),
            postDiscoverySubmitOutcomeHandler.Handle,
            Unauthorised,
            ct);

    [Function("DiscoveryCurationBan")]
    public Task<HttpResponseData> Ban(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "DiscoveryCuration/{resultId:guid}/ban")]
        HttpRequestData req,
        Guid resultId,
        CancellationToken ct) =>
        HandleRequest(
            req,
            ["curate"],
            resultId,
            postDiscoveryChannelBanHandler.Handle,
            Unauthorised,
            ct);

    /// <summary>
    /// Existing films ranked for one discovery result (#2058). Query: <c>q</c> (text, or a film, IMDb or TMDB id;
    /// blank uses the result's title) and <c>limit</c> (default 10, at most 200).
    /// </summary>
    [Function("DiscoveryCurationFilmCandidates")]
    public Task<HttpResponseData> FilmCandidates(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get",
            Route = "DiscoveryCuration/{resultId:guid}/film-candidates")]
        HttpRequestData req,
        Guid resultId,
        CancellationToken ct) =>
        HandleRequest(
            req,
            ["curate"],
            new DiscoveryFilmCandidatesQuery(resultId),
            getDiscoveryFilmCandidatesHandler.Handle,
            Unauthorised,
            ct);

    // #1703: discovery identity holds. Same scope as the list (curate); resolve also refuses curate:supervised.
    [Function("DiscoveryIdentityHoldsGet")]
    public Task<HttpResponseData> GetHolds(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "DiscoveryCuration/holds")]
        HttpRequestData req,
        CancellationToken ct) =>
        HandleRequest(
            req,
            ["curate"],
            getDiscoveryIdentityHoldsHandler.Handle,
            Unauthorised,
            ct);

    [Function("DiscoveryIdentityHoldResolve")]
    public Task<HttpResponseData> ResolveHold(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "DiscoveryCuration/holds/{holdId:guid}/resolve")]
        HttpRequestData req,
        Guid holdId,
        [FromBody] Dtos.DiscoveryIdentityHoldResolveRequest body,
        CancellationToken ct) =>
        HandleRequest(
            req,
            ["curate"],
            new DiscoveryIdentityHoldResolveRoute(holdId, body.PodcastId),
            postDiscoveryIdentityHoldResolveHandler.Handle,
            Unauthorised,
            ct);

    [Function("DiscoveryIdentityHoldDismiss")]
    public Task<HttpResponseData> DismissHold(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "DiscoveryCuration/holds/{holdId:guid}/dismiss")]
        HttpRequestData req,
        Guid holdId,
        CancellationToken ct) =>
        HandleRequest(
            req,
            ["curate"],
            holdId,
            postDiscoveryIdentityHoldDismissHandler.Handle,
            Unauthorised,
            ct);
}
