using System.Text.Json.Serialization;

namespace Api.Dtos;

public class EpisodePublishRequest
{
    [JsonPropertyName("post")]
    public bool Post { get; set; }

    [JsonPropertyName("tweet")]
    public bool Tweet { get; set; }

    [JsonPropertyName("blueskyPost")]
    public bool BlueskyPost { get; set; }

    /// <summary>
    /// With <c>tweet</c>: whether the X post counts towards the daily X limit (#2321). Omitted means it does. A counted
    /// post is refused when the limit is spent.
    /// </summary>
    [JsonPropertyName("countsTowardsDailyLimit")]
    public bool? CountsTowardsDailyLimit { get; set; }
}
