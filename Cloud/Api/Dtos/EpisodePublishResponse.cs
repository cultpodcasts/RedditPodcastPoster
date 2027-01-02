using System.Text.Json.Serialization;

namespace Api.Dtos;

public class EpisodePublishResponse(Guid PodcastId)
{
    [JsonPropertyName("posted")]
    public bool? Posted { get; set; }

    [JsonPropertyName("tweeted")]
    public bool? Tweeted { get; set; }

    [JsonPropertyName("blueskyPosted")]
    public bool? BlueskyPosted { get; set; }

    [JsonPropertyName("failedTweetContent")]
    public string? FailedTweetContent { get; set; }

    /// <summary>
    /// Why the tweet failed when <see cref="FailedTweetContent"/> is set. <c>usage-capped</c> means X credits are
    /// exhausted (402); the curator should top up at the X console (website#744).
    /// </summary>
    [JsonPropertyName("tweetFailureReason")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TweetFailureReason { get; set; }

    /// <summary>Value of <see cref="TweetFailureReason"/> when X returned 402 / usage-capped.</summary>
    public const string TweetFailureUsageCapped = "usage-capped";

    /// <summary>
    /// Value of <see cref="TweetFailureReason"/> when a counted post was not sent because the daily X limit is spent
    /// (#2321). <see cref="FailedTweetContent"/> is not set.
    /// </summary>
    public const string TweetFailureDailyLimitSpent = "daily-limit-spent";

    /// <summary>
    /// Value of <see cref="TweetFailureReason"/> when a counted post was not sent because the daily X limit could not be
    /// checked (#2321).
    /// </summary>
    public const string TweetFailureDailyLimitUnavailable = "daily-limit-unavailable";

    [JsonPropertyName("podcastId")]
    public Guid? PodcastId { get; init; } = PodcastId;

    /// <summary>Why nothing was published, on a refused request (e.g. held for approval, #1484).</summary>
    [JsonPropertyName("message")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Message { get; set; }

    public bool Updated()
    {
        return (Posted.HasValue && Posted.Value) ||
               (Tweeted.HasValue && Tweeted.Value) ||
               (BlueskyPosted.HasValue && BlueskyPosted.Value);
    }
}