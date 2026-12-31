using System.Text.Json.Serialization;

namespace RedditPodcastPoster.Cloudflare.Models;

/// <summary>The result of a KV bulk write or delete.</summary>
public class KVBulkResult
{
    /// <summary>Keys Cloudflare did not apply, although it answered 200.</summary>
    [JsonPropertyName("unsuccessful_keys")]
    public string[]? UnsuccessfulKeys { get; set; }
}
