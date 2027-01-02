using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.ContentPublisher.Publishers;

public class DiscoveryBadgeRefresher(
    IDiscoveryBadgePublisher publisher,
    IDiscoverySubmissionsRepository submissions,
    IDiscoveryIdentityHoldStore identityHolds,
    IStagedSubmissionRepository stagedSubmissions) : IDiscoveryBadgeRefresher
{
    public async Task Refresh()
    {
        await publisher.PublishSubmissions(submissions);
        await publisher.PublishIdentityHolds(identityHolds);
        await publisher.PublishPendingSubmissions(stagedSubmissions);
    }
}
