namespace RedditPodcastPoster.PushSubscriptions.Configuration;

/// <summary>
/// Push notifications for discovery reviews, shared by the Api (new AI review, #1777) and the Discovery host
/// (overdue review sweep, #1782). Section <c>discoveryReviewNotifications</c>. Everything is off by default and
/// nothing is required, so no host fails at startup.
/// </summary>
public class DiscoveryReviewNotificationsOptions
{
    public const string SectionName = "discoveryReviewNotifications";

    /// <summary>Switch for the new-review push only. It never enables the overdue sweep.</summary>
    public bool Enabled { get; set; }

    /// <summary>Switch for the pending-submission push (#2331, default off).</summary>
    public bool PendingSubmissionsEnabled { get; set; }

    /// <summary>Own switch for the overdue sweep (default off), independent of <see cref="Enabled"/>.</summary>
    public bool OverdueEnabled { get; set; }

    /// <summary>
    /// Longest a caller waits for the push before giving up (the review is already durable). Default 5 seconds;
    /// a value of zero or less uses the default.
    /// </summary>
    public TimeSpan PushTimeout { get; set; } = DefaultPushTimeout;

    /// <summary>An Unprocessed report older than this with no AI submission is overdue. Default 10 minutes; zero or less uses the default.</summary>
    public TimeSpan OverdueAfter { get; set; } = DefaultOverdueAfter;

    /// <summary>Reports older than this are never alerted, so enabling does not flood with backlog. Default 12 hours; zero or less uses the default.</summary>
    public TimeSpan MaxAge { get; set; } = DefaultMaxAge;

    public static readonly TimeSpan DefaultPushTimeout = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan DefaultOverdueAfter = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan DefaultMaxAge = TimeSpan.FromHours(12);

    public TimeSpan EffectivePushTimeout => PushTimeout > TimeSpan.Zero ? PushTimeout : DefaultPushTimeout;
    public TimeSpan EffectiveOverdueAfter => OverdueAfter > TimeSpan.Zero ? OverdueAfter : DefaultOverdueAfter;
    public TimeSpan EffectiveMaxAge => MaxAge > TimeSpan.Zero ? MaxAge : DefaultMaxAge;
}
