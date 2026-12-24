using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Auth0.Extensions;
using RedditPodcastPoster.Auth0.Models;
using RedditPodcastPoster.Auth0.Validators;

namespace Api.Factories;

public class ClientPrincipalFactory(
    IAuth0TokenValidator auth0TokenValidator,
    ILogger<ClientPrincipalFactory> logger) : IClientPrincipalFactory
{
    private const string Bearer = "Bearer ";

    public async Task<ClientPrincipal?> CreateAsync(HttpRequestData request)
    {
        var auth = request.Headers.TryGetValues("Authorization", out var claims);
        if (auth)
        {
            if (claims != null && claims.Any())
            {
                logger.LogInformation("Has Authorization header.");
                return await GetAuth0ClientPrincipalAsync(claims);
            }

            logger.LogError("Has Authorization header but no claims.");
        }

        return null;
    }

    private async Task<ClientPrincipal?> GetAuth0ClientPrincipalAsync(IEnumerable<string> claims)
    {
        var bearer = claims
            .Where(x => x.StartsWith(Bearer))
            .Select(x => x.Substring(Bearer.Length))
            .First();

        var validatedToken = await auth0TokenValidator.GetClaimsPrincipalAsync(bearer);
        if (validatedToken == null)
        {
            logger.LogWarning("No client-principal.");
            return null;
        }

        return validatedToken.ToClientPrincipal();
    }
}