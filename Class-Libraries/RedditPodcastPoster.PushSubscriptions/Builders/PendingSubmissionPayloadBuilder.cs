using RedditPodcastPoster.PushSubscriptions.Dtos;

namespace RedditPodcastPoster.PushSubscriptions.Builders;

public static class PendingSubmissionPayloadBuilder
{
    public const string Title = "New pending submission";
    public const string Body = "A submitted link is waiting on the pending submissions page.";
    public const string Tag = "pending-submissions";
    public const string PendingPath = "/pending";

    public static Payload Build(DateTimeOffset timestamp)
    {
        var url = new Uri(PendingPath, UriKind.Relative);
        return new NotificationBuilder()
            .WithTitle(Title)
            .WithBody(Body)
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
