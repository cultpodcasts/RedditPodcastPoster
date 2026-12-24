using Azure.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace RedditPodcastPoster.EdgeApi.Identity;

/// <summary>
/// A console's api Worker token: the developer's own Azure CLI sign-in (<c>az login</c>), so no secret is stored
/// (RPP #2023). Always enabled, so a console never falls back to Auth0. <c>AzureCliCredential</c> does not cache,
/// so the token is held in memory until shortly before it expires; nothing is persisted. A failed sign-in is remembered
/// for the run, so a long run does not start <c>az</c> again for every promotion; run it again after <c>az login</c>.
/// </summary>
public sealed class AzureCliApiWorkerToken(
    IOptions<EntraOptions> options,
    IAzureCliCredentialFactory credentialFactory,
    ILogger<AzureCliApiWorkerToken> logger) : IApiWorkerIdentityToken
{
    private const string ScopePrefix = "api://";
    private static readonly TimeSpan ExpiryMargin = TimeSpan.FromMinutes(5);
    private readonly EntraOptions _options = options.Value;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private AccessToken? _token;
    private Exception? _failure;

    public bool IsEnabled => true;

    public async Task<string> GetToken(CancellationToken cancellationToken)
    {
        var scope = _options.Scope?.Trim();
        if (scope?.StartsWith(ScopePrefix, StringComparison.OrdinalIgnoreCase) != true)
        {
            throw new InvalidOperationException(
                "Set entra:Scope (api://{appId}/.default) in user secrets; this console signs in to the api Worker with Entra.");
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_token is { } held && held.ExpiresOn - ExpiryMargin > DateTimeOffset.UtcNow)
            {
                return held.Token;
            }

            if (_failure != null)
            {
                throw new InvalidOperationException(
                    "The Azure CLI sign-in failed earlier in this run. Run 'az login' and run again.", _failure);
            }

            var tenantId = string.IsNullOrWhiteSpace(_options.TenantId) ? null : _options.TenantId.Trim();
            try
            {
                var token = await credentialFactory.Create(tenantId)
                    .GetTokenAsync(new TokenRequestContext([scope]), cancellationToken);
                _token = token;
                return token.Token;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _failure = ex;
                logger.LogWarning(ex,
                    "Api Worker token: the Azure CLI could not get an Entra token for scope {Scope}. " +
                    "Run 'az login' for the Cult Podcasts tenant.",
                    scope);
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}
