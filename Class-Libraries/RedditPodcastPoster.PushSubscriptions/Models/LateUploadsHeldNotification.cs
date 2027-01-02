namespace RedditPodcastPoster.PushSubscriptions.Models;

/// <summary>Late uploads newly held for a curator to decide (#2308).</summary>
public record LateUploadsHeldNotification(int NumberOfUploads)
{
    public override string ToString()
    {
        var uploads = NumberOfUploads == 1 ? "upload" : "uploads";
        return $"{NumberOfUploads} late {uploads} waiting for a decision.";
    }
}
