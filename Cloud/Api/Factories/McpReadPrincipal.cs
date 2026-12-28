using RedditPodcastPoster.Auth0.Models;

namespace Api.Factories;

/// <summary>A caller of an MCP read route, and whether its token was issued for the MCP resource.</summary>
public record McpReadPrincipal(ClientPrincipal Principal, bool IsMcpResource);
