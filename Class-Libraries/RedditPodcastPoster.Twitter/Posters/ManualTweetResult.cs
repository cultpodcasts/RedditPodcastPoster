using RedditPodcastPoster.Twitter.Models;

namespace RedditPodcastPoster.Twitter.Posters;

/// <summary>Why a counted manual post was not sent to X (#2321).</summary>
public enum ManualTweetRefusal
{
    None = 0,

    /// <summary>The day's X posting budget is spent.</summary>
    DailyLimitSpent,

    /// <summary>The day's count could not be read or written, so nothing was sent (fail closed).</summary>
    DailyLimitUnavailable
}

/// <summary><see cref="Response"/> is null exactly when <see cref="Refusal"/> is not None.</summary>
public record ManualTweetResult(ManualTweetRefusal Refusal, PostTweetResponse? Response);
