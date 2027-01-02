using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Cosmos;

namespace RedditPodcastPoster.Models.Social;

/// <summary>
/// Cosmos LookUps singleton: how many X posts (every X post carries a URL, so every post is billed on the
/// Create-with-URL price) have been reserved for one UTC day. It is the daily spend guard's source of truth across
/// hourly runs and Indexer instances (#1203). The count resets by replacing <see cref="Day"/> when the UTC date
/// changes, so the document never grows. Not <see cref="IFileKeyed"/>: operational state, not a backup artefact
/// (same stance as <see cref="XApiRateLimitState"/>).
/// </summary>
[CosmosSelector(ModelType.XDailyPostSpend)]
public sealed class XDailyPostSpend : CosmosSelector
{
    public static readonly Guid _Id = Guid.Parse("5d2e9a47-1c83-4f6b-b0a9-73e4c8d1f256");

    public XDailyPostSpend()
    {
        Id = _Id;
        ModelType = ModelType.XDailyPostSpend;
    }

    /// <summary>The UTC date the <see cref="Posts"/> count belongs to, as <c>yyyy-MM-dd</c>.</summary>
    [JsonPropertyName("day")]
    [JsonPropertyOrder(10)]
    public string Day { get; set; } = string.Empty;

    /// <summary>URL posts reserved (sent, or possibly sent) on <see cref="Day"/>.</summary>
    [JsonPropertyName("posts")]
    [JsonPropertyOrder(11)]
    public int Posts { get; set; }

    /// <summary>
    /// When the latest automatic post was claimed, for <see cref="XPostSpacing"/> (#2268). Kept when the day rolls, so
    /// spacing holds across midnight. Null until the first automatic post.
    /// </summary>
    [JsonPropertyName("lastAutomaticPostUtc")]
    [JsonPropertyOrder(12)]
    public DateTime? LastAutomaticPostUtc { get; set; }

    /// <summary>The value to put back when the latest claim sends nothing.</summary>
    [JsonPropertyName("previousAutomaticPostUtc")]
    [JsonPropertyOrder(13)]
    public DateTime? PreviousAutomaticPostUtc { get; set; }

    /// <summary>
    /// When the latest post made by hand went out (#2321). Spacing counts from the later of this and
    /// <see cref="LastAutomaticPostUtc"/>; a released automatic claim leaves it alone.
    /// </summary>
    [JsonPropertyName("lastManualPostUtc")]
    [JsonPropertyOrder(14)]
    public DateTime? LastManualPostUtc { get; set; }
}
