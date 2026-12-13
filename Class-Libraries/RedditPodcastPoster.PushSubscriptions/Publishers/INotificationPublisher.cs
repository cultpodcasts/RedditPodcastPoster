using RedditPodcastPoster.PushSubscriptions.Models;

namespace RedditPodcastPoster.PushSubscriptions.Publishers;

public interface INotificationPublisher
{
    public Task SendDiscoveryNotification(DiscoveryNotification discoveryNotification);

    /// <summary>Pushes one notification, to every subscription, that a new AI discovery review awaits a supervisor.</summary>
    public Task SendDiscoveryReviewNotification(DiscoveryReviewNotification discoveryReviewNotification);
}
