using RedditPodcastPoster.Twitter.Models;

namespace Api.Models;

/// <summary>
/// What an un-tweet did on X for one item. <see cref="PostId"/> is the stored X post id of a tweet that is still live
/// (null once it is gone, and for items tweeted before the id was stored), so the curator can delete it by hand.
/// </summary>
public readonly record struct TweetRetraction(bool Gone, RemoveTweetState State, string? PostId)
{
    public static TweetRetraction Deleted { get; } = new(true, RemoveTweetState.Deleted, null);
}
