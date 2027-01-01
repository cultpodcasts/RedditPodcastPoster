namespace RedditPodcastPoster.Models.Social;

/// <summary>
/// How automatic X posts are spread over the day (#2268). The UTC day is cut into as many equal windows as the daily
/// budget allows posts. An automatic post is due when it is in a later window than the previous automatic post and at
/// least half a window after it. A window that passes with nothing posted is lost, never made up later.
/// </summary>
public static class XPostSpacing
{
    /// <summary>
    /// The earliest UTC time the automatic post after one made at <paramref name="lastAutomaticPostUtc"/> is due.
    /// <paramref name="postsPerDay"/> must be greater than 0.
    /// </summary>
    public static DateTime NextDueUtc(DateTime lastAutomaticPostUtc, int postsPerDay)
    {
        var window = TimeSpan.FromDays(1) / postsPerDay;
        var windowsElapsed = lastAutomaticPostUtc.TimeOfDay.Ticks / window.Ticks;
        var nextWindowTicks = Math.Min((windowsElapsed + 1) * window.Ticks, TimeSpan.TicksPerDay);
        var nextWindow = lastAutomaticPostUtc.Date.AddTicks(nextWindowTicks);
        var minimumGap = lastAutomaticPostUtc + window / 2;
        return nextWindow > minimumGap ? nextWindow : minimumGap;
    }
}
