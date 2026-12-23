namespace RedditPodcastPoster.EdgeApi.Identity;

/// <summary>Section <c>entra</c>: the Functions' managed-identity token for the api Worker (RPP #1918). Not secrets.</summary>
public sealed class EntraOptions
{
    /// <summary><c>api://{appId}/.default</c>. Empty or absent means the callers use Auth0 client credentials.</summary>
    public string? Scope { get; set; }

    /// <summary>Client id of the Function app's user-assigned managed identity.</summary>
    public string? ManagedIdentityClientId { get; set; }
}
