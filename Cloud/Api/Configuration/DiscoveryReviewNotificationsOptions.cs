namespace Api.Configuration;

/// <summary>
/// Push notification when a new AI discovery review arrives (a supervised submit saves a Pending submission).
/// Section <c>discoveryReviewNotifications</c>. Off by default and nothing is required, so no host fails at startup.
/// </summary>
public class DiscoveryReviewNotificationsOptions
{
    public const string SectionName = "discoveryReviewNotifications";

    public bool Enabled { get; set; }
}
