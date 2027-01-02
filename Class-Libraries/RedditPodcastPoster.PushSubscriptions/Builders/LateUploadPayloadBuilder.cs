using RedditPodcastPoster.PushSubscriptions.Dtos;
using RedditPodcastPoster.PushSubscriptions.Models;

namespace RedditPodcastPoster.PushSubscriptions.Builders;

public static class LateUploadPayloadBuilder
{
    public const string HeldTitle = "Late upload to decide";
    public const string HeldTag = "late-upload";
    public const string ApprovalTitle = "Late upload choice to approve";
    public const string ApprovalTag = "late-upload-approval";

    /// <summary>The website page where held late uploads are decided.</summary>
    public const string Path = "/late-uploads";

    public static Payload Build(LateUploadsHeldNotification notification, DateTimeOffset timestamp) =>
        Build(HeldTitle, notification.ToString(), HeldTag, timestamp);

    public static Payload Build(LateUploadApprovalNotification notification, DateTimeOffset timestamp) =>
        Build(ApprovalTitle, notification.ToString(), ApprovalTag, timestamp);

    private static Payload Build(string title, string body, string tag, DateTimeOffset timestamp)
    {
        var url = new Uri(Path, UriKind.Relative);
        return new NotificationBuilder()
            .WithTitle(title)
            .WithBody(body)
            .WithIcon("assets/cultpodcasts.svg")
            .WithDefaultAction(ActionOperation.NavigateLastFocusedOrOpen, url)
            .WithAction("Decide", "decide", actionOperation: ActionOperation.NavigateLastFocusedOrOpen, url: url)
            .WithBadge("assets/cultpodcasts-badge.svg")
            .WithRenotify(true)
            .WithRequireInteraction(true)
            .WithSilent(false)
            .WithTag(tag)
            .WithTimestamp(timestamp)
            .WithVibrate([200, 100, 200])
            .Build();
    }
}
