using System.Text;
using System.Text.Json;
using Api.Configuration;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Auth0.Extensions;
using RedditPodcastPoster.Auth0.Models;
using RedditPodcastPoster.Auth0.Validators;

namespace Api.Factories;

public class ClientPrincipalFactory(
    IAuth0TokenValidator auth0TokenValidator,
    IOptions<HostingOptions> hostingOptions,
    ILogger<ClientPrincipalFactory> logger) : IClientPrincipalFactory
{
    private const string Bearer = "Bearer ";
    private static readonly JsonSerializerOptions PrincipalSerializerOptions = new() {PropertyNameCaseInsensitive = true};
    private readonly HostingOptions _hostingOptions = hostingOptions.Value;

    public async Task<ClientPrincipal?> CreateAsync(HttpRequestData request)
    {
        if (_hostingOptions.UseAppServiceAuthentication &&
            request.Headers.TryGetValues("X-MS-CLIENT-PRINCIPAL", out var principalHeader) &&
            principalHeader.Any())
        {
            logger.LogInformation("Has X-MS-CLIENT-PRINCIPAL header.");
            return GetAppServiceAuthClientPrincipal(principalHeader);
        }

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
            .FirstOrDefault();

        if (bearer == null)
        {
            logger.LogWarning("No bearer token.");
            return null;
        }

        var validatedToken = await auth0TokenValidator.GetClaimsPrincipalAsync(bearer);
        if (validatedToken == null)
        {
            logger.LogWarning("No client-principal.");
            return null;
        }

        return validatedToken.ToClientPrincipal();
    }

    private static ClientPrincipal? GetAppServiceAuthClientPrincipal(IEnumerable<string> claims)
    {
        try
        {
            var json = Encoding.UTF8.GetString(Convert.FromBase64String(claims.First()));
            return JsonSerializer.Deserialize<ClientPrincipal>(json, PrincipalSerializerOptions);
        }
        catch (Exception)
        {
            return null;
        }
    }
}