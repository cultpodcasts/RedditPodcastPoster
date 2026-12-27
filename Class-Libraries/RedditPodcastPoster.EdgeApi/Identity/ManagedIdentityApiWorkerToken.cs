using Azure.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace RedditPodcastPoster.EdgeApi.Identity;

/// <summary>
/// Gets the api Worker token from the user-assigned managed identity. Registered as a singleton: one credential,
/// so Azure.Identity's in-memory token cache serves every call. A rejected (401) token is not dropped, because
/// the credential would return the same one; a 401 means the Worker or the Entra set-up needs fixing.
/// </summary>
public sealed class ManagedIdentityApiWorkerToken(
    IOptions<EntraOptions> options,
    IManagedIdentityCredentialFactory credentialFactory,
    ILogger<ManagedIdentityApiWorkerToken> logger) : IApiWorkerIdentityToken
{
    private const string ScopePrefix = "api://";
    private readonly EntraOptions _options = options.Value;
    private readonly Lock _credentialGate = new();
    private TokenCredential? _credential;
    private int _loggedSource;

    public bool IsEnabled
    {
        get
        {
            // Anything else, such as "off", switches managed identity off (the rollback value in Key Vault).
            var enabled = _options.Scope?.Trim().StartsWith(ScopePrefix, StringComparison.OrdinalIgnoreCase) == true;
            LogSourceOnce(enabled);
            return enabled;
        }
    }

    public async Task<string> GetToken(CancellationToken cancellationToken)
    {
        if (!IsEnabled)
        {
            throw new InvalidOperationException("entra:Scope is not an api:// scope.");
        }

        try
        {
            var token = await Credential().GetTokenAsync(
                new TokenRequestContext([_options.Scope!.Trim()]), cancellationToken);
            return token.Token;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex,
                "Api Worker token: the managed identity could not get an Entra token for scope {Scope}. " +
                "Auth0 is not used instead while entra:Scope is set.",
                _options.Scope);
            throw;
        }
    }

    private TokenCredential Credential()
    {
        lock (_credentialGate)
        {
            if (_credential is null)
            {
                if (string.IsNullOrWhiteSpace(_options.ManagedIdentityClientId))
                {
                    throw new InvalidOperationException(
                        "entra:Scope is set but entra:ManagedIdentityClientId is empty.");
                }

                _credential = credentialFactory.Create(_options.ManagedIdentityClientId.Trim());
            }

            return _credential;
        }
    }

    private void LogSourceOnce(bool enabled)
    {
        if (Interlocked.Exchange(ref _loggedSource, 1) == 1)
        {
            return;
        }

        logger.LogWarning(
            "Api Worker token source for the D1 search writer and hero curation: {Source}.",
            enabled ? "managed identity (Entra)" : "Auth0 client credentials (entra:Scope is not an api:// scope)");
    }
}
