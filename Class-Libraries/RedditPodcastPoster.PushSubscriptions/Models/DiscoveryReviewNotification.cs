namespace RedditPodcastPoster.PushSubscriptions.Models;

/// <summary>A new AI discovery review (a Pending supervised submission) awaiting a human supervisor.</summary>
public record DiscoveryReviewNotification(Guid SubmissionId, int NumberOfReports, int NumberOfResults)
{
    public override string ToString()
    {
        var reports = NumberOfReports == 1 ? "report" : "reports";
        return $"{NumberOfResults} picked from {NumberOfReports} {reports} awaiting review.";
    }
}
