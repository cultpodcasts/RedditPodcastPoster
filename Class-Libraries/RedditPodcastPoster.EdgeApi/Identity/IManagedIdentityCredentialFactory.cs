using Azure.Core;
using Azure.Identity;

namespace RedditPodcastPoster.EdgeApi.Identity;

public interface IManagedIdentityCredentialFactory
{
    TokenCredential Create(string clientId);
}

public sealed class ManagedIdentityCredentialFactory : IManagedIdentityCredentialFactory
{
    public TokenCredential Create(string clientId) =>
        new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(clientId));
}
