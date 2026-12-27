using RedditPodcastPoster.Twitter.Configuration;

namespace RedditPodcastPoster.Twitter.Posters;

/// <summary>
/// How much of the daily X budget an item may use (#1203 / #1993). Pure, and shared by <see cref="Tweeter"/> and the
/// posting-queue read (#2034) so the two cannot disagree.
/// </summary>
public static class XPostDailyCaps
{
    /// <summary><c>DailyUrlPostCap - K</c>: a negative reserve counts as 0, and the result is never negative.</summary>
    public static int NonHero(TwitterOptions options) =>
        Math.Max(0, options.DailyUrlPostCap - Math.Max(0, options.HeroReserveSlots));

    /// <summary>
    /// For a queue in posting order (true = hero), whether each item fits what is left of today's budget after
    /// <paramref name="postsToday"/>. As in a posting run, the first item that does not fit stops the queue.
    /// </summary>
    public static IReadOnlyList<bool> Fits(IReadOnlyList<bool> heroes, int postsToday, TwitterOptions options)
    {
        var fits = new bool[heroes.Count];
        var used = postsToday;
        for (var i = 0; i < heroes.Count; i++)
        {
            if (used >= (heroes[i] ? options.DailyUrlPostCap : NonHero(options)))
            {
                break;
            }

            fits[i] = true;
            used++;
        }

        return fits;
    }
}
