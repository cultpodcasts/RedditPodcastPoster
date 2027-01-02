using RedditPodcastPoster.Models.Episodes;

namespace RedditPodcastPoster.Twitter.Posters;

/// <summary>
/// An X post made by a person (the Api publish, the Poster console's targeted post), as opposed to the automatic run of
/// <see cref="Tweeter"/> (#2321).
/// </summary>
public interface IManualTweetPoster
{
    /// <summary>
    /// Sends one post. When <paramref name="countsTowardsDailyLimit"/> is true it takes a slot of the day's X budget
    /// first and is refused, unsent, when none can be taken. Counted or not, a post that went out delays the next
    /// automatic one.
    /// </summary>
    Task<ManualTweetResult> PostTweet(
        PodcastEpisode podcastEpisode,
        Uri? shortUrl,
        bool hasShareImage,
        bool countsTowardsDailyLimit);
}
