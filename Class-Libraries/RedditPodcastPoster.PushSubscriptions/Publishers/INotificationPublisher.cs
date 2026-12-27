using RedditPodcastPoster.PushSubscriptions.Models;

namespace RedditPodcastPoster.PushSubscriptions.Publishers;

public interface INotificationPublisher
{
    public Task SendDiscoveryNotification(DiscoveryNotification discoveryNotification);

    /// <summary>Pushes one notification, to every subscription, that a new AI discovery review awaits a supervisor.</summary>
    public Task SendDiscoveryReviewNotification(DiscoveryReviewNotification discoveryReviewNotification);

    /// <summary>Pushes one notification, to every subscription, that discovery reports are overdue for an AI review.</summary>
    public Task SendDiscoveryReviewOverdueNotification(DiscoveryReviewOverdueNotification notification);
}
