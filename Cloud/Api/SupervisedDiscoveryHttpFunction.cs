using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Api.Configuration;
using Api.Factories;
using Api.Handlers;
using Api.Services.Discovery;
using Azure.Diagnostics;
using RedditPodcastPoster.Auth0.Models;

namespace Api;

/// <summary>
/// Base for the controllers with a route that also takes a supervised curator's MCP sign-in (#2224): the two discovery
/// controllers and the episode controller. It is apart from the shared bases so that no other controller can use it.
/// </summary>
public abstract class SupervisedDiscoveryHttpFunction(
    IClientPrincipalFactory clientPrincipalFactory,
    IOptions<HostingOptions> hostingOptions,
    IMemoryProbeOrchestrator memoryProbeOrchestrator,
    ILogger logger)
    : MemoryProbedHttpBaseClass(clientPrincipalFactory, hostingOptions, memoryProbeOrchestrator, logger)
{
    private readonly IClientPrincipalFactory _clientPrincipalFactory = clientPrincipalFactory;
    private readonly ILogger _logger = logger;

    /// <summary>
    /// The only routes where an MCP-resource token may do more than read what <see cref="HandleMcpReadRequest{T}"/>
    /// allows (#2224): the discovery room read, the caller's own submissions (list and one), the supervised submit and
    /// an episode's proposable fields (<c>GET episode/{podcast}/{episodeId}</c>).
    /// Such a token must be a person's sign-in, not a machine (client-credentials) token (#2242). It needs <c>use:mcp</c>, <c>curate</c> and <c>curate:supervised</c>, and must carry neither
    /// <c>supervise</c> nor <c>admin</c>, so a submit is held for a supervisor and only the caller's own submissions
    /// are shown. Every other caller is handled by
    /// <c>HandleRequest</c> with <paramref name="roles"/>. Do not use it on another route.
    /// </summary>
    protected async Task<HttpResponseData> HandleSupervisedDiscoveryRequest(
        HttpRequestData req,
        string[] roles,
        Func<IHandlerContext, CancellationToken, Task<HttpResponseData>> authorised,
        Func<IHandlerContext, CancellationToken, Task<HttpResponseData>> unauthorised,
        CancellationToken ct)
    {
        var caller = await _clientPrincipalFactory.CreateForMcpReadAsync(req);
        return caller is { IsMcpResource: true }
            ? await HandleMcpSupervisedRequest(
                req,
                caller.Principal,
                0,
                (ctx, _, token) => authorised(ctx, token),
                (ctx, _, token) => unauthorised(ctx, token),
                ct)
            : await HandleRequest(req, roles, authorised, unauthorised, ct);
    }

    /// <inheritdoc cref="HandleSupervisedDiscoveryRequest"/>
    protected Task<HttpResponseData> HandleSupervisedDiscoveryRequest<T>(
        HttpRequestData req,
        string[] roles,
        T model,
        Func<IHandlerContext, T, CancellationToken, Task<HttpResponseData>> authorised,
        Func<IHandlerContext, T, CancellationToken, Task<HttpResponseData>> unauthorised,
        CancellationToken ct) =>
        HandleSupervisedDiscoveryRequest(req, roles, model, authorised, authorised, unauthorised, ct);

    /// <inheritdoc cref="HandleSupervisedDiscoveryRequest"/>
    /// <param name="mcpAuthorised">Runs in place of <paramref name="authorised"/> for an MCP-resource token.</param>
    protected async Task<HttpResponseData> HandleSupervisedDiscoveryRequest<T>(
        HttpRequestData req,
        string[] roles,
        T model,
        Func<IHandlerContext, T, CancellationToken, Task<HttpResponseData>> authorised,
        Func<IHandlerContext, T, CancellationToken, Task<HttpResponseData>> mcpAuthorised,
        Func<IHandlerContext, T, CancellationToken, Task<HttpResponseData>> unauthorised,
        CancellationToken ct)
    {
        var caller = await _clientPrincipalFactory.CreateForMcpReadAsync(req);
        return caller is { IsMcpResource: true }
            ? await HandleMcpSupervisedRequest(req, caller.Principal, model, mcpAuthorised, unauthorised, ct)
            : await HandleRequest(req, roles, model, authorised, unauthorised, ct);
    }

    /// <summary>
    /// An MCP-resource token on a supervised discovery route. Only the token's own permissions count:
    /// <c>hosting:UserRoles</c> is not applied.
    /// </summary>
    private async Task<HttpResponseData> HandleMcpSupervisedRequest<T>(
        HttpRequestData req,
        ClientPrincipal principal,
        T model,
        Func<IHandlerContext, T, CancellationToken, Task<HttpResponseData>> authorised,
        Func<IHandlerContext, T, CancellationToken, Task<HttpResponseData>> unauthorised,
        CancellationToken ct)
    {
        return await HandleWithMemoryProbe(req, async () =>
        {
            _logger.Log(RequestLineLevel, "{method} initiated for '{url}' / '{httpMethod}'.",
                nameof(HandleMcpSupervisedRequest), req.Url, req.Method);
            var ctx = new HandlerContext(req, principal);
            using var actor = BeginAuditActor(principal);

            if (!principal.IsMachine &&
                principal.HasScope("use:mcp") &&
                principal.HasScope(DiscoveryPermissions.Curate) &&
                principal.HasScope(DiscoveryPermissions.CurateSupervised) &&
                !principal.HasScope(DiscoveryPermissions.Supervise) &&
                !principal.HasScope(DiscoveryPermissions.Admin))
            {
                return await authorised(ctx, model, ct);
            }

            _logger.LogWarning("{method} Unauthorised.", nameof(HandleMcpSupervisedRequest));
            return await unauthorised(ctx, model, ct);
        });
    }
}
