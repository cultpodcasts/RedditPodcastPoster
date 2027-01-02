using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.ContentPublisher.Publishers;

/// <summary>
/// Publishes the toolbar's Discovery badge data to R2 (#2261). Best effort: neither method throws, and neither takes
/// the caller's cancellation token, because the write that triggered it has already committed.
/// </summary>
public interface IDiscoveryBadgePublisher
{
    Task PublishSubmissions(IDiscoverySubmissionsRepository source);

    Task PublishIdentityHolds(IDiscoveryIdentityHoldStore source);

    /// <summary>The waiting staged submissions (#2331). Best effort, like the others.</summary>
    Task PublishPendingSubmissions(IStagedSubmissionRepository source);
}
