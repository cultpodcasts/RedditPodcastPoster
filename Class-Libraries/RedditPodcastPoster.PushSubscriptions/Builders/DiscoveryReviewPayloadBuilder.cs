using RedditPodcastPoster.PushSubscriptions.Dtos;
using RedditPodcastPoster.PushSubscriptions.Models;

namespace RedditPodcastPoster.PushSubscriptions.Builders;

public static class DiscoveryReviewPayloadBuilder
{
    public const string Title = "New AI discovery review";
    public const string Tag = "discovery-review";
    public const string ReviewPath = "/discovery-review";

    public static Payload Build(DiscoveryReviewNotification notification, DateTimeOffset timestamp)
    {
        var url = new Uri(ReviewPath, UriKind.Relative);
        return new NotificationBuilder()
            .WithTitle(Title)
            .WithBody(notification.ToString())
            .WithIcon("assets/cultpodcasts.svg")
            .WithDefaultAction(ActionOperation.NavigateLastFocusedOrOpen, url)
            .WithAction("Review", "review", actionOperation: ActionOperation.NavigateLastFocusedOrOpen, url: url)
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
