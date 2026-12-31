using System.Text.Json.Serialization;

namespace RedditPodcastPoster.Cloudflare.Models;

/// <summary>The result of a KV <c>bulk/get</c>.</summary>
public class KVValues
{
    [JsonPropertyName("values")]
    public Dictionary<string, string?>? Values { get; set; }
}
