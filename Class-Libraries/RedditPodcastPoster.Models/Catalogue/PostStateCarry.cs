namespace RedditPodcastPoster.Models.Catalogue;

/// <summary>
/// #1898: moving or attaching an item must not delete its social-post state; the state goes with it. Every route that
/// hard-deletes a source episode row and keeps the item on a target that can be posted (a film, TV episode, news
/// report or podcast episode) calls <see cref="Carry"/> in the same write as the attach, so the target is never saved
/// unflagged and the hourly Tweet and Bluesky jobs (which skip a <c>Tweeted</c> / <c>BlueskyPosted</c> item) cannot
/// post the same video again.
/// <para>
/// Rule: a flag is only ever raised, never lowered, and a target's own post ids are never overwritten. The target
/// takes the source's id only when it has none of its own; <c>posted</c> (Reddit) is OR-ed.
/// </para>
/// <para>
/// #1911: only real posts are carried. <see cref="IPromotable.TweetSkipReason"/> is the one skip marker (a permanent
/// "this item cannot form an X post", for example <c>title-too-long</c>); it describes the source's own title budget
/// and is not a post, so carrying it would suppress the target for ever with nothing posted. A source whose only X
/// state is a skip reason carries nothing; a source with a real tweet carries the tweet and not the skip reason.
/// </para>
/// </summary>
public static class PostStateCarry
{
    /// <summary>
    /// True when <paramref name="item"/> holds state that <see cref="Carry"/> would move: it was posted to Reddit, X or
    /// Bluesky. A skip reason alone is not a post (#1911).
    /// </summary>
    public static bool HasPostState(IPromotable item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Posted || HasTweet(item) || item.BlueskyPosted;
    }

    private static bool HasTweet(IPromotable item) =>
        item.OldTweeted == true || !string.IsNullOrWhiteSpace(item.TweetPost);

    /// <summary>Carries <paramref name="source"/>'s state onto <paramref name="target"/>. True when the target changed.</summary>
    public static bool Carry(IPromotable source, IPromotable target)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        var changed = false;

        if (source.Posted && !target.Posted)
        {
            target.Posted = true;
            changed = true;
        }

        if (HasTweet(source))
        {
            var targetWasTweeted = target.Tweeted;
            if (string.IsNullOrWhiteSpace(target.TweetPost) && !string.IsNullOrWhiteSpace(source.TweetPost))
            {
                target.TweetPost = source.TweetPost;
                changed = true;
            }

            if (!targetWasTweeted && source.OldTweeted == true)
            {
                target.OldTweeted = true;
                changed = true;
            }
        }

        if (source.BlueskyPosted)
        {
            var targetWasPosted = target.BlueskyPosted;
            if (string.IsNullOrWhiteSpace(target.BlueskyPost) && !string.IsNullOrWhiteSpace(source.BlueskyPost))
            {
                target.BlueskyPost = source.BlueskyPost;
                changed = true;
            }

            if (!targetWasPosted && source.OldBlueskyPosted == true)
            {
                target.OldBlueskyPosted = true;
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>
    /// #1911: undo of a carry. Lowers the target's tweet id and Bluesky post when, and only when, each equals the
    /// source's (an equal id proves it came from the source). It never lowers a legacy flag (<c>tweeted</c> /
    /// <c>bluesky</c>, <see cref="IPromotable.OldTweeted"/> / <see cref="IPromotable.OldBlueskyPosted"/>), whether
    /// <see cref="Carry"/> copied it or the target held it itself: the two cannot be told apart. So release is fully
    /// effective only when the source has an id and no legacy flag, or the target was unflagged; for a source that held
    /// a legacy flag as well as an id, the id is lowered but the target stays tweeted / Bluesky-posted (safe: it can only
    /// suppress a post). The caller decides whether the tweet's link now resolves to the source; call this only then.
    /// True when the target changed.
    /// </summary>
    public static bool Release(IPromotable source, IPromotable target)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        var changed = false;

        if (!string.IsNullOrWhiteSpace(source.TweetPost) &&
            string.Equals(source.TweetPost, target.TweetPost, StringComparison.Ordinal))
        {
            target.TweetPost = null;
            changed = true;
        }

        if (!string.IsNullOrWhiteSpace(source.BlueskyPost) &&
            string.Equals(source.BlueskyPost, target.BlueskyPost, StringComparison.Ordinal))
        {
            target.BlueskyPost = null;
            changed = true;
        }

        return changed;
    }
}
