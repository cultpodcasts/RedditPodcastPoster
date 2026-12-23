using Azure.Core;
using Azure.Identity;

namespace RedditPodcastPoster.EdgeApi.Identity;

public interface IAzureCliCredentialFactory
{
    TokenCredential Create(string? tenantId);
}

public sealed class AzureCliCredentialFactory : IAzureCliCredentialFactory
{
    public TokenCredential Create(string? tenantId) =>
        new AzureCliCredential(new AzureCliCredentialOptions { TenantId = tenantId });
}
