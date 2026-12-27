using RedditPodcastPoster.EntitySearchIndexer.Models;
using RedditPodcastPoster.Twitter.Models;

namespace Api.Models;

public class EpisodeUpdateOutcome
{
    public bool? TweetDeleted { get; set; }

    /// <summary>The X result when the tweet was not deleted (null when it was deleted, or no delete was asked for).</summary>
    public RemoveTweetState? TweetRemoveState { get; set; }

    /// <summary>The stored X post id of a tweet that is still live after a failed delete.</summary>
    public string? TweetPostId { get; set; }

    public bool? BlueskyPostDeleted { get; set; }
    public EntitySearchIndexerResponse? SearchIndexer { get; set; }

    /// <summary>Records the un-tweet result. Null (nothing was requested) leaves every tweet field unset.</summary>
    public void RecordTweet(TweetRetraction? retraction)
    {
        if (retraction is null)
        {
            return;
        }

        TweetDeleted = retraction.Value.Gone;
        if (!retraction.Value.Gone)
        {
            TweetRemoveState = retraction.Value.State;
            TweetPostId = string.IsNullOrWhiteSpace(retraction.Value.PostId) ? null : retraction.Value.PostId;
        }
    }
}
