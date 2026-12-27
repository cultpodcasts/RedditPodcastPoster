using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.UrlSubmission.Models;

namespace Api.Services.Discovery;

/// <summary>
/// Records a discovery identity hold (#1703) when ingest meets a video that several podcasts could own, instead of
/// failing the item with <see cref="AmbiguousPodcastNameException"/>.
/// </summary>
public interface IDiscoveryIdentityHoldRecorder
{
    /// <summary>
    /// Creates the hold for <paramref name="result"/> (candidates from the exception, a preselected candidate when the
    /// result makes exactly one obvious), or refreshes it while it is still open. A hold that was already resolved or
    /// dismissed is returned unchanged, never reopened. Idempotent per discovery result.
    /// </summary>
    Task<DiscoveryIdentityHold> RecordAsync(
        Guid[] documentIds,
        DiscoveryResult result,
        AmbiguousPodcastNameException ambiguity,
        CancellationToken cancellationToken);
}
