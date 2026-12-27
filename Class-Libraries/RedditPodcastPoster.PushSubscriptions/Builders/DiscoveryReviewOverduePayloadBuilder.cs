using RedditPodcastPoster.PushSubscriptions.Dtos;
using RedditPodcastPoster.PushSubscriptions.Models;

namespace RedditPodcastPoster.PushSubscriptions.Builders;

public static class DiscoveryReviewOverduePayloadBuilder
{
    public const string Title = "Discovery review overdue";
    public const string Tag = "discovery-review-overdue";

    /// <summary>Where an Unprocessed report can actually be curated.</summary>
    public const string DiscoveryPath = "/discovery";

    public static Payload Build(DiscoveryReviewOverdueNotification notification, DateTimeOffset timestamp)
    {
        var url = new Uri(DiscoveryPath, UriKind.Relative);
        return new NotificationBuilder()
            .WithTitle(Title)
            .WithBody(notification.ToString())
            .WithIcon("assets/cultpodcasts.svg")
            .WithDefaultAction(ActionOperation.NavigateLastFocusedOrOpen, url)
            .WithAction("Discover", "discover", actionOperation: ActionOperation.NavigateLastFocusedOrOpen, url: url)
            .WithBadge("assets/cultpodcasts-badge.svg")
            .WithRenotify(true)
            .WithRequireInteraction(true)
            .WithSilent(false)
            .WithTag(Tag)
            .WithTimestamp(timestamp)
            .WithVibrate([200, 100, 200])
            .Build();
    }
}
