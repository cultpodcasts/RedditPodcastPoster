using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.ContentPublisher.Publishers;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.PushSubscriptions.Configuration;
using RedditPodcastPoster.PushSubscriptions.Publishers;

namespace Api.Services;

/// <summary>
/// Pushes that a submitted link is waiting (#2331). A full curator's own item sends nothing: the push is for work
/// someone else has to look at.
/// </summary>
public class StagedSubmissionWaitingNotifier(
    INotificationPublisher notificationPublisher,
    IOptions<DiscoveryReviewNotificationsOptions> options,
    ILogger<StagedSubmissionWaitingNotifier> logger) : IStagedSubmissionWaitingNotifier
{
    private const string FullCurator = "curate";

    public async Task NewItem(StagedSubmission submission)
    {
        if (!options.Value.PendingSubmissionsEnabled
            || submission.State is not (StagedSubmissionState.Staged or StagedSubmissionState.AwaitingSupervisorReview)
            || submission.Submitter.Permission == FullCurator)
        {
            return;
        }

        try
        {
            var send = notificationPublisher.SendPendingSubmissionNotification();
            // A send that outlives the wait is abandoned, not cancelled: observe a late fault.
            _ = send.ContinueWith(
                t => logger.LogWarning(t.Exception, "Pending submission push failed for '{SubmissionId}'.",
                    submission.Id),
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            await send.WaitAsync(options.Value.EffectivePushTimeout);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Pending submission push not confirmed for '{SubmissionId}'; the item is saved.",
                submission.Id);
        }
    }
}
