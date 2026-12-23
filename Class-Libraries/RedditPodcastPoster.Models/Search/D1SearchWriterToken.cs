using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Cosmos;

namespace RedditPodcastPoster.Models.Search;

/// <summary>
/// Cosmos LookUps singleton holding the Auth0 M2M access token of the D1 search writer, shared by every process so a
/// new process does not request its own (#1918; Auth0 meters M2M token issues). <b>The token is a credential:</b>
/// never log it and never add this type to a download, export or publish. It is deliberately not
/// <see cref="IFileKeyed"/>, so it cannot be added to the file-keyed LookUps backup, and it expires with the token
/// (<see cref="TimeToLiveSeconds"/>). It is a class, not a record, so <c>ToString()</c> never prints the token.
/// </summary>
[CosmosSelector(ModelType.D1SearchWriterToken)]
public sealed class D1SearchWriterToken : CosmosSelector
{
    public static readonly Guid _Id = Guid.Parse("9a3d5e27-61c4-4b8f-a0e2-3f7b1d94c6a5");

    public D1SearchWriterToken()
    {
        Id = _Id;
        ModelType = ModelType.D1SearchWriterToken;
    }

    [JsonPropertyName("accessToken")]
    [JsonPropertyOrder(10)]
    public string? AccessToken { get; set; }

    [JsonPropertyName("expiresUtc")]
    [JsonPropertyOrder(11)]
    public DateTimeOffset ExpiresUtc { get; set; }

    /// <summary>
    /// A hash of the Auth0 domain, client id and audience the token was issued for, so a process configured for
    /// another tenant, client or API does not use it.
    /// </summary>
    [JsonPropertyName("issuedFor")]
    [JsonPropertyOrder(12)]
    public string? IssuedFor { get; set; }

    /// <summary>Cosmos deletes the document this many seconds after the write: the token's remaining lifetime.</summary>
    [JsonPropertyName("ttl")]
    [JsonPropertyOrder(13)]
    public int? TimeToLiveSeconds { get; set; }
}
