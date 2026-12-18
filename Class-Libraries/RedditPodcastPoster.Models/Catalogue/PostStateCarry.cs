namespace RedditPodcastPoster.Models.Catalogue;

/// <summary>
/// #1898: moving or attaching an item must not delete its social-post state; the state goes with it. Every route that
/// hard-deletes a source episode row and keeps the item on a target that can be posted (a film, TV episode, news
/// report or podcast episode) calls <see cref="Carry"/> in the same write as the attach, so the target is never saved
/// unflagged and the hourly Tweet and Bluesky jobs (which skip a <c>Tweeted</c> / <c>BlueskyPosted</c> item) cannot
/// post the same video again.
/// <para>
/// Rule: a flag is only ever raised, never lowered, and a target's own post ids are never overwritten. The target
/// takes the source's id or skip reason only when it has none of its own; <c>posted</c> (Reddit) is OR-ed.
/// </para>
/// </summary>
public static class PostStateCarry
{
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

        if (source.Tweeted)
        {
            var targetWasTweeted = target.Tweeted;
            if (string.IsNullOrWhiteSpace(target.TweetPost) && !string.IsNullOrWhiteSpace(source.TweetPost))
            {
                target.TweetPost = source.TweetPost;
                changed = true;
            }

            if (!targetWasTweeted)
            {
                if (source.OldTweeted == true)
                {
                    target.OldTweeted = true;
                    changed = true;
                }

                if (!string.IsNullOrWhiteSpace(source.TweetSkipReason))
                {
                    target.TweetSkipReason = source.TweetSkipReason;
                    changed = true;
                }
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
}
