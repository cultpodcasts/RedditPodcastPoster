using System.IdentityModel.Tokens.Jwt;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using RedditPodcastPoster.Auth0.Configuration;
using RedditPodcastPoster.Auth0.Models;
using RedditPodcastPoster.DependencyInjection;

namespace RedditPodcastPoster.Auth0.Validators;

public class Auth0TokenValidator(
    IAsyncInstance<ICollection<SecurityKey>?> securityKeysProvider,
    IOptions<Auth0ValidationOptions> options,
    ILogger<Auth0TokenValidator> logger) : IAuth0TokenValidator
{
    private readonly Auth0ValidationOptions _options =
        options.Value ?? throw new ArgumentNullException($"Missing '{nameof(Auth0ValidationOptions)}'");

    public Task<ValidatedToken?> GetClaimsPrincipalAsync(string auth0Bearer) =>
        Validate(auth0Bearer, [_options.Audience]);

    public async Task<(ValidatedToken Token, bool IsMcpResource)?> GetMcpReadClaimsPrincipalAsync(string auth0Bearer)
    {
        var validated = await Validate(auth0Bearer, [_options.Audience, _options.McpAudience]);
        if (validated == null)
        {
            return null;
        }

        // Any MCP audience in the token holds it to the stricter MCP rule.
        var isMcpResource = validated.ClaimsPrincipal.Claims.Any(x => x.Type == "aud" && x.Value == _options.McpAudience);
        return (validated, isMcpResource);
    }

    private async Task<ValidatedToken?> Validate(string auth0Bearer, string[] audiences)
    {
        var securityKeys = await securityKeysProvider.GetAsync();
        var trustedIssuers = _options.GetTrustedIssuers();
        var validationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuers = trustedIssuers,
            ValidateAudience = true,
            ValidAudiences = audiences,
            ValidateIssuerSigningKey = true,
            IssuerSigningKeys = securityKeys,
            ValidateLifetime = true
        };
        var handler = new JwtSecurityTokenHandler();
        try
        {
            var claimsPrincipal = handler.ValidateToken(auth0Bearer, validationParameters, out var token);
            if (claimsPrincipal == null || token == null)
            {
                logger.LogWarning(
                    "Unable to validate token. Claim-principal null: {B}. Validated-token null: {B1}.", claimsPrincipal == null, token == null);
                return null;
            }

            logger.LogInformation(
                "Token valid. TrustedIssuers={TrustedIssuerCount}, TrustStagingIssuer={TrustStagingIssuer}.",
                trustedIssuers.Count,
                _options.TrustsStagingIssuer);
            return new ValidatedToken(claimsPrincipal, token);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Failure validating token.");
        }

        return null;
    }
}
