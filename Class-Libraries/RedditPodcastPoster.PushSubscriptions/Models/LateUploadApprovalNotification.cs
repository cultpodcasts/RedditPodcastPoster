namespace RedditPodcastPoster.PushSubscriptions.Models;

/// <summary>A supervised curator's choice for a held late upload, waiting for a supervisor (#2308).</summary>
public record LateUploadApprovalNotification(string PodcastName, string Title)
{
    public override string ToString() => $"{PodcastName}: {Title} awaits approval.";
}
