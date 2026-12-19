using System.Text.Json.Serialization;

namespace RedditPodcastPoster.Models.Catalogue;

/// <summary>
/// The social-post state of an item that was attached to another entry which has no posted fields of its own
/// (a <see cref="Films.FilmTrailer"/> or a <see cref="TvShows.TvShowTrailer"/>), so the state travels with the item
/// instead of being deleted with the source episode row (#1898). Same names and semantics as
/// <see cref="IPromotable"/>. Never read by the posting jobs: a trailer entry is not a post candidate, so this can
/// never cause a post. Omitted from the document when the source had no state.
/// </summary>
public sealed class SocialPostState
{
    [JsonPropertyName("posted")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Posted { get; set; }

    [JsonPropertyName("tweeted")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? OldTweeted { get; set; }

    [JsonPropertyName("tweetPost")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TweetPost { get; set; }

    [JsonPropertyName("tweetSkipReason")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TweetSkipReason { get; set; }

    [JsonPropertyName("bluesky")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? OldBlueskyPosted { get; set; }

    [JsonPropertyName("blueskyPost")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BlueskyPost { get; set; }

    /// <summary>The state of <paramref name="source"/>, or null when nothing was posted, tweeted or skipped.</summary>
    public static SocialPostState? From(IPromotable source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var state = new SocialPostState
        {
            Posted = source.Posted,
            OldTweeted = source.OldTweeted,
            TweetPost = source.TweetPost,
            TweetSkipReason = source.TweetSkipReason,
            OldBlueskyPosted = source.OldBlueskyPosted,
            BlueskyPost = source.BlueskyPost
        };
        return state.Posted || source.Tweeted || source.BlueskyPosted ? state : null;
    }

    /// <summary>
    /// #1905: a trailer saved by code from before #1898 holds no state while its source episode row still exists (an
    /// interrupted attach). Returns the state to write onto such a trailer: the episode's state when the trailer has
    /// none, else null (nothing to write). An existing state is never replaced, so the resume stays idempotent and
    /// an unposted episode writes nothing.
    /// </summary>
    public static SocialPostState? BackfillFor(SocialPostState? existing, IPromotable source) =>
        existing is null ? From(source) : null;
}
