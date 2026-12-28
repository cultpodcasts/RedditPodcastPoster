using System.Text.Json.Serialization;

namespace RedditPodcastPoster.Cloudflare.Models;

public class KVListResultInfo
{
    /// <summary>Set while there are more keys to list.</summary>
    [JsonPropertyName("cursor")]
    public string? Cursor { get; set; }
}
