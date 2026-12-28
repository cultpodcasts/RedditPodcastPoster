using Microsoft.Azure.Functions.Worker.Http;
using Api.Models;

namespace Api.Handlers.Discovery;

public interface IPostDiscoveryCurationHandler
{
    Task<HttpResponseData> Handle(
        IHandlerContext ctx,
        DiscoverySubmitRequest model,
        CancellationToken c);

    /// <summary>As <see cref="Handle"/>, for a caller who signed in over MCP: the reports are capped (#2241).</summary>
    Task<HttpResponseData> HandleFromMcpSignIn(
        IHandlerContext ctx,
        DiscoverySubmitRequest model,
        CancellationToken c);
}
