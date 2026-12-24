using Azure.Core;
using Azure.Identity;

namespace RedditPodcastPoster.EdgeApi.Identity;

public interface IAzureCliCredentialFactory
{
    TokenCredential Create(string? tenantId);
}

public sealed class AzureCliCredentialFactory : IAzureCliCredentialFactory
{
    /// <summary>A cold <c>az</c> start on Windows can exceed Azure.Identity's default of 13 seconds.</summary>
    public static readonly TimeSpan ProcessTimeout = TimeSpan.FromSeconds(60);

    public static AzureCliCredentialOptions CredentialOptions(string? tenantId) =>
        new() { TenantId = tenantId, ProcessTimeout = ProcessTimeout };

    public TokenCredential Create(string? tenantId) => new AzureCliCredential(CredentialOptions(tenantId));
}
