using Microsoft.Azure.Functions.Worker.Http;
using RedditPodcastPoster.Auth0.Models;

namespace Api.Factories;

public interface IClientPrincipalFactory
{
    Task<ClientPrincipal?> CreateAsync(HttpRequestData request);

    /// <summary>
    /// For the MCP read routes and the supervised discovery routes (#2224) only: as <see cref="CreateAsync"/>, and also
    /// accepts an MCP-resource token.
    /// </summary>
    Task<McpReadPrincipal?> CreateForMcpReadAsync(HttpRequestData request);
}