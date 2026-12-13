namespace RedditPodcastPoster.PushSubscriptions.Models;

/// <summary>Discovery reports still Unprocessed (no AI review submitted) after the overdue threshold.</summary>
public record DiscoveryReviewOverdueNotification(int NumberOfReports, TimeSpan OverdueAfter)
{
    public override string ToString()
    {
        var reports = NumberOfReports == 1 ? "report" : "reports";
        var minutes = (int) Math.Round(OverdueAfter.TotalMinutes);
        return $"{NumberOfReports} discovery {reports} waiting over {minutes} minutes with no AI review.";
    }
}
