namespace Api.Configuration;

/// <summary>
/// Push notification when a new AI discovery review arrives (a supervised submit saves a Pending submission).
/// Section <c>discoveryReviewNotifications</c>. Off by default and nothing is required, so no host fails at startup.
/// </summary>
public class DiscoveryReviewNotificationsOptions
{
    public const string SectionName = "discoveryReviewNotifications";

    public bool Enabled { get; set; }

    /// <summary>
    /// Longest the submit waits for the push before giving up (the review is already durable). Default 5 seconds;
    /// a value of zero or less uses the default.
    /// </summary>
    public TimeSpan PushTimeout { get; set; } = DefaultPushTimeout;

    public static readonly TimeSpan DefaultPushTimeout = TimeSpan.FromSeconds(5);
}
