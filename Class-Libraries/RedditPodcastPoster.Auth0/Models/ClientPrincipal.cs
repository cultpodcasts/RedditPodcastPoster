using System.Security.Claims;
using System.Text.Json.Serialization;

namespace RedditPodcastPoster.Auth0.Models;

public class ClientPrincipal
{
    [JsonPropertyName("auth_typ")]
    public string IdentityProvider { get; set; } = "";

    [JsonPropertyName("name_typ")]
    public string NameClaimType { get; set; } = "";

    [JsonPropertyName("role_typ")]
    public string RoleClaimType { get; set; } = "";

    [JsonPropertyName("claims")]
    public IEnumerable<ClientPrincipalClaim> Claims { get; set; } = [];

    [JsonIgnore]
    public string? Subject => Claims.SingleOrDefault(x => x.Type == ClaimTypes.NameIdentifier)?.Value;

    /// <summary>The application the token was issued to (<c>azp</c>, or <c>client_id</c>), if it says.</summary>
    [JsonIgnore]
    public string? ClientId => Claims.FirstOrDefault(x => x.Type is "azp" or "client_id")?.Value;

    /// <summary>
    /// A machine token (client credentials): no person behind it. A person's token also carries
    /// <see cref="ClientId"/>, so that alone says nothing.
    /// </summary>
    [JsonIgnore]
    public bool IsMachine =>
        Claims.Any(x => x.Type == "gty" && x.Value == "client-credentials") ||
        Subject?.EndsWith("@clients", StringComparison.Ordinal) == true;

    public bool HasScope(string scope)
    {
        if (Claims.Any(x => x.Type == "permissions" && x.Value == scope))
        {
            return true;
        }

        // Auth0 also puts granted APIs in the space-delimited OAuth `scope` claim
        // (same parity as the Cloudflare Worker hasPermission helper).
        var oauthScope = Claims.FirstOrDefault(x => x.Type is "scope" or "scp")?.Value;
        if (string.IsNullOrWhiteSpace(oauthScope))
        {
            return false;
        }

        return oauthScope.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Contains(scope);
    }
}
