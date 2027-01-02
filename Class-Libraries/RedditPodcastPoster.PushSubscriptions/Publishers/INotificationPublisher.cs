using RedditPodcastPoster.PushSubscriptions.Models;

namespace RedditPodcastPoster.PushSubscriptions.Publishers;

public interface INotificationPublisher
{
    public Task SendDiscoveryNotification(DiscoveryNotification discoveryNotification);

    /// <summary>Pushes one notification, to every subscription, that a new AI discovery review awaits a supervisor.</summary>
    public Task SendDiscoveryReviewNotification(DiscoveryReviewNotification discoveryReviewNotification);

    /// <summary>Pushes one notification, to every subscription, that discovery reports are overdue for an AI review.</summary>
    public Task SendDiscoveryReviewOverdueNotification(DiscoveryReviewOverdueNotification notification);

    /// <summary>Pushes one notification, to every subscription, that late uploads are held for a decision.</summary>
    public Task SendLateUploadsHeldNotification(LateUploadsHeldNotification notification);

    /// <summary>Pushes one notification, to every subscription, that a supervised choice awaits a supervisor.</summary>
    public Task SendLateUploadApprovalNotification(LateUploadApprovalNotification notification);
}
