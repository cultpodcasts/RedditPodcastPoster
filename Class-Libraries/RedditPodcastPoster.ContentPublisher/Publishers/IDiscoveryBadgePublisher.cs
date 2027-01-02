using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.ContentPublisher.Publishers;

/// <summary>
/// Publishes the admin menu's badge data to R2 (#2261, #2308). Best effort: no method throws, and none takes
/// the caller's cancellation token, because the write that triggered it has already committed.
/// </summary>
public interface IDiscoveryBadgePublisher
{
    Task PublishSubmissions(IDiscoverySubmissionsRepository source);

    Task PublishIdentityHolds(IDiscoveryIdentityHoldStore source);

    Task PublishLateUploads(ILateUploadHoldStore source);
}
