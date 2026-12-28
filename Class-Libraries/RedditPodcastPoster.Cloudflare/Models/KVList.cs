using System.Text.Json.Serialization;

namespace RedditPodcastPoster.Cloudflare.Models;

public class KVList
{
    [JsonPropertyName("result")]
    public IEnumerable<KVListResult> Result { get; set; } = null!;

    [JsonPropertyName("result_info")]
    public KVListResultInfo? ResultInfo { get; set; }

}
