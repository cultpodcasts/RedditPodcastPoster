namespace RedditPodcastPoster.EdgeApi.Identity;

/// <summary>
/// Section <c>entra</c>: the Entra token for the api Worker, from the Functions' managed identity (RPP #1918) or a
/// console developer's Azure CLI sign-in (RPP #2023). Not secrets.
/// </summary>
public sealed class EntraOptions
{
    /// <summary>
    /// <c>api://{appId}/.default</c>. In the Functions, any value not starting with <c>api://</c> (empty, absent,
    /// <c>off</c>) means they use Auth0 client credentials; Key Vault cannot hold a blank secret, so the off switch
    /// needs a word. Consoles have no Auth0 fallback for hero curation.
    /// </summary>
    public string? Scope { get; set; }

    /// <summary>Client id of the Function app's user-assigned managed identity.</summary>
    public string? ManagedIdentityClientId { get; set; }

    /// <summary>Consoles only: tenant for the Azure CLI token. Empty means the CLI's current tenant.</summary>
    public string? TenantId { get; set; }
}
