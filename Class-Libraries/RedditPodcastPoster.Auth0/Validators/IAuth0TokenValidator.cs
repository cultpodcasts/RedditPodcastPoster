using RedditPodcastPoster.Auth0.Models;

namespace RedditPodcastPoster.Auth0.Validators;

public interface IAuth0TokenValidator
{
    /// <summary>Accepts the Api audience only.</summary>
    Task<ValidatedToken?> GetClaimsPrincipalAsync(string auth0Bearer);

    /// <summary>
    /// Also accepts the MCP resource audience. Only for the MCP read routes and the supervised discovery routes
    /// (#2224): the caller must apply the MCP rule when <c>IsMcpResource</c> is true.
    /// </summary>
    Task<(ValidatedToken Token, bool IsMcpResource)?> GetMcpReadClaimsPrincipalAsync(string auth0Bearer);
}
