namespace RedditPodcastPoster.ContentPublisher.Models;

/// <summary>
/// R2 object `pending-submission-badges` (#2331): one UTC expiry per waiting staged submission, by state. Items expire
/// by Cosmos ttl with no write, so the reader counts only the entries later than now.
/// </summary>
public class PendingSubmissionBadges
{
    public int Version { get; set; } = 1;
    public DateTime PublishedAt { get; set; }

    /// <summary>Items in `Staged`: waiting for a curator.</summary>
    public IReadOnlyList<DateTime> Staged { get; set; } = [];

    /// <summary>Items in `AwaitingSupervisorReview`.</summary>
    public IReadOnlyList<DateTime> AwaitingSupervisorReview { get; set; } = [];
}
