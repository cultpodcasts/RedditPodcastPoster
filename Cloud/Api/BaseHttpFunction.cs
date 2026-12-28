using System.Net;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Api.Configuration;
using Api.Factories;
using Api.Handlers;
using Api.Services.Discovery;
using RedditPodcastPoster.Auth0.Models;
using RedditPodcastPoster.Persistence.Abstractions.Auditing;

namespace Api;

public abstract class BaseHttpFunction(
    IClientPrincipalFactory clientPrincipalFactory,
    IOptions<HostingOptions> hostingOptions,
    ILogger logger
)
{
    private readonly HostingOptions _hostingOptions = hostingOptions.Value;

    /// <summary>
    /// The level of the line naming a request's url and method. A controller whose routes are polled lowers it,
    /// because logs are not sampled and count against the workspace's daily cap (#2115).
    /// </summary>
    protected virtual LogLevel RequestLineLevel => LogLevel.Information;

    protected virtual async Task<HttpResponseData> HandleRequest(
        HttpRequestData req,
        string[] roles,
        Func<IHandlerContext, CancellationToken, Task<HttpResponseData>> authorised,
        Func<IHandlerContext, CancellationToken, Task<HttpResponseData>> unauthorised,
        CancellationToken ct)
    {
        logger.Log(RequestLineLevel, "{method} initiated for '{url}' / '{httpMethod}'.",
            nameof(HandleRequest), req.Url, req.Method);
        var isAuthorised = false;
        var roleCtr = 0;
        var clientPrincipal = await clientPrincipalFactory.CreateAsync(req);
        var ctx = new HandlerContext(req, clientPrincipal);
        using var actor = BeginAuditActor(clientPrincipal);

        if (!_hostingOptions.TestMode)
        {
            while (!isAuthorised && roleCtr < roles.Length)
            {
                var scope = roles[roleCtr++];
                if (clientPrincipal != null)
                {
                    isAuthorised = clientPrincipal.HasScope(scope) || _hostingOptions.UserRoles.Contains(scope);
                }
            }
        }

        if (isAuthorised || roles.Contains("*"))
        {
            logger.LogDebug("{method} Authorised.", nameof(HandleRequest));
            var response = await authorised(ctx, ct);
            logger.LogDebug("{method} Response Gathered.", nameof(HandleRequest));
            return response;
        }

        logger.LogWarning("{method} Unauthorised.", nameof(HandleRequest));
        return await unauthorised(ctx, ct);
    }

    protected virtual async Task<HttpResponseData> HandleRequest<T>(
        HttpRequestData req,
        string[] roles,
        T model,
        Func<IHandlerContext, T, CancellationToken, Task<HttpResponseData>> authorised,
        Func<IHandlerContext, T, CancellationToken, Task<HttpResponseData>> unauthorised,
        CancellationToken ct)
    {
        logger.Log(RequestLineLevel, "{method} initiated for '{url}' / '{httpMethod}'.",
            nameof(HandleRequest), req.Url, req.Method);
        var isAuthorised = false;
        var roleCtr = 0;
        var clientPrincipal = await clientPrincipalFactory.CreateAsync(req);
        var ctx = new HandlerContext(req, clientPrincipal);
        using var actor = BeginAuditActor(clientPrincipal);

        while (!isAuthorised && roleCtr < roles.Length)
        {
            var scope = roles[roleCtr++];
            if (clientPrincipal != null)
            {
                isAuthorised = clientPrincipal.HasScope(scope) || _hostingOptions.UserRoles.Contains(scope);
            }
        }

        if (isAuthorised)
        {
            logger.LogDebug("{method} Authorised.", nameof(HandleRequest));
            var response = await authorised(ctx, model, ct);
            logger.LogDebug("{method} Response Gathered.", nameof(HandleRequest));
            return response;
        }

        logger.LogWarning("{method} Unauthorised.", nameof(HandleRequest));
        return await unauthorised(ctx, model, ct);
    }

    protected virtual async Task<HttpResponseData> HandlePublicRequest<T>(
        HttpRequestData req,
        T model,
        Func<IHandlerContext, T, CancellationToken, Task<HttpResponseData>> authorised,
        Func<IHandlerContext, T, CancellationToken, Task<HttpResponseData>> unauthorised,
        CancellationToken ct)
    {
        logger.Log(RequestLineLevel, "{method} initiated for '{url}' / '{httpMethod}'.",
            nameof(HandlePublicRequest), req.Url, req.Method);
        var clientPrincipal = await clientPrincipalFactory.CreateAsync(req);
        var ctx = new HandlerContext(req, clientPrincipal);
        using var actor = BeginAuditActor(clientPrincipal);
        var isAuthorised = clientPrincipal != null;

        if (isAuthorised)
        {
            logger.LogDebug("{method} Authorised.", nameof(HandlePublicRequest));
            var response = await authorised(ctx, model, ct);
            logger.LogDebug("{method} Response Gathered.", nameof(HandlePublicRequest));
            return response;
        }

        logger.LogWarning("{method} Unauthorised.", nameof(HandlePublicRequest));
        return await unauthorised(ctx, model, ct);
    }

    protected Task<HttpResponseData> HandleMcpReadRequest(
        HttpRequestData req,
        string apiRole,
        Func<IHandlerContext, CancellationToken, Task<HttpResponseData>> authorised,
        Func<IHandlerContext, CancellationToken, Task<HttpResponseData>> unauthorised,
        CancellationToken ct) =>
        HandleMcpReadRequest(
            req,
            apiRole,
            0,
            (ctx, _, token) => authorised(ctx, token),
            (ctx, _, token) => unauthorised(ctx, token),
            ct);

    /// <summary>
    /// A query that MCP may also read (cultpodcasts/Api#455, #2142). An Api-audience caller needs
    /// <paramref name="apiRole"/> (the role the query otherwise asks for) or <c>read:mcp</c>; an MCP-resource token
    /// needs <c>use:mcp</c> and <c>admin</c>. No caller is authorised in <c>TestMode</c>. Never use it for a command.
    /// </summary>
    protected virtual async Task<HttpResponseData> HandleMcpReadRequest<T>(
        HttpRequestData req,
        string apiRole,
        T model,
        Func<IHandlerContext, T, CancellationToken, Task<HttpResponseData>> authorised,
        Func<IHandlerContext, T, CancellationToken, Task<HttpResponseData>> unauthorised,
        CancellationToken ct)
    {
        logger.Log(RequestLineLevel, "{method} initiated for '{url}' / '{httpMethod}'.",
            nameof(HandleMcpReadRequest), req.Url, req.Method);
        var caller = await clientPrincipalFactory.CreateForMcpReadAsync(req);
        var ctx = new HandlerContext(req, caller?.Principal);

        if (!_hostingOptions.TestMode && caller != null && MayRead(caller, apiRole))
        {
            return await authorised(ctx, model, ct);
        }

        logger.LogWarning("{method} Unauthorised.", nameof(HandleMcpReadRequest));
        return await unauthorised(ctx, model, ct);
    }

    /// <summary>
    /// The only routes where an MCP-resource token may do more than read what <see cref="HandleMcpReadRequest{T}"/>
    /// allows (#2224): the discovery room read, the caller's own submissions (list and one) and the supervised submit.
    /// Such a token needs <c>use:mcp</c>, <c>curate</c> and <c>curate:supervised</c>, and must carry neither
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
        var caller = await clientPrincipalFactory.CreateForMcpReadAsync(req);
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
    protected async Task<HttpResponseData> HandleSupervisedDiscoveryRequest<T>(
        HttpRequestData req,
        string[] roles,
        T model,
        Func<IHandlerContext, T, CancellationToken, Task<HttpResponseData>> authorised,
        Func<IHandlerContext, T, CancellationToken, Task<HttpResponseData>> unauthorised,
        CancellationToken ct)
    {
        var caller = await clientPrincipalFactory.CreateForMcpReadAsync(req);
        return caller is { IsMcpResource: true }
            ? await HandleMcpSupervisedRequest(req, caller.Principal, model, authorised, unauthorised, ct)
            : await HandleRequest(req, roles, model, authorised, unauthorised, ct);
    }

    /// <summary>
    /// An MCP-resource token on a supervised discovery route. Only the token's own permissions count:
    /// <c>hosting:UserRoles</c> is not applied, and no caller is authorised in <c>TestMode</c>.
    /// </summary>
    protected virtual async Task<HttpResponseData> HandleMcpSupervisedRequest<T>(
        HttpRequestData req,
        ClientPrincipal principal,
        T model,
        Func<IHandlerContext, T, CancellationToken, Task<HttpResponseData>> authorised,
        Func<IHandlerContext, T, CancellationToken, Task<HttpResponseData>> unauthorised,
        CancellationToken ct)
    {
        logger.Log(RequestLineLevel, "{method} initiated for '{url}' / '{httpMethod}'.",
            nameof(HandleMcpSupervisedRequest), req.Url, req.Method);
        var ctx = new HandlerContext(req, principal);
        using var actor = BeginAuditActor(principal);

        if (!_hostingOptions.TestMode &&
            principal.HasScope("use:mcp") &&
            principal.HasScope(DiscoveryPermissions.Curate) &&
            principal.HasScope(DiscoveryPermissions.CurateSupervised) &&
            !principal.HasScope(DiscoveryPermissions.Supervise) &&
            !principal.HasScope(DiscoveryPermissions.Admin))
        {
            return await authorised(ctx, model, ct);
        }

        logger.LogWarning("{method} Unauthorised.", nameof(HandleMcpSupervisedRequest));
        return await unauthorised(ctx, model, ct);
    }

    private bool MayRead(McpReadPrincipal caller, string apiRole)
    {
        var principal = caller.Principal;
        if (caller.IsMcpResource)
        {
            return principal.HasScope("use:mcp") && principal.HasScope("admin");
        }

        return principal.HasScope(apiRole) || _hostingOptions.UserRoles.Contains(apiRole) ||
               principal.HasScope("read:mcp");
    }

    /// <summary>The caller, for the audit log (#1937). A caller with no subject leaves the host's own task.</summary>
    private static IDisposable? BeginAuditActor(ClientPrincipal? principal)
    {
        if (principal?.Subject is not { Length: > 0 } subject)
        {
            return null;
        }

        return AuditActorAccessor.Begin(principal.IsMachine
            ? AuditActor.System(AuditTaskNames.ApiInternalJob, principal.ClientId)
            : AuditActor.Person(subject));
    }

    protected static Task<HttpResponseData> Unauthorised(IHandlerContext ctx, CancellationToken ct)
    {
        return ctx.Json(HttpStatusCode.Unauthorized, new { Message = "Unauthorised" }, ct);
    }

    protected static Task<HttpResponseData> Unauthorised<T>(IHandlerContext ctx, T _, CancellationToken ct)
    {
        return Unauthorised(ctx, ct);
    }
}
