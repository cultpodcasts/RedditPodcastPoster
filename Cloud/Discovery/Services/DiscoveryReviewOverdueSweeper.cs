using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PushSubscriptions.Configuration;
using RedditPodcastPoster.PushSubscriptions.Models;
using RedditPodcastPoster.PushSubscriptions.Publishers;

namespace Discovery.Services;

public interface IDiscoveryReviewOverdueSweeper
{
    /// <summary>Alerts once, in one batched push, for each Unprocessed report overdue for an AI review. Never throws.</summary>
    /// <returns>The number of reports claimed (alerted) by this run.</returns>
    Task<int> Sweep(CancellationToken cancellationToken);
}

/// <summary>
/// #1782. A report is overdue when it is still Unprocessed (no AI submission has held it) longer than
/// <see cref="DiscoveryReviewNotificationsOptions.OverdueAfter"/> since its Cosmos save time, and younger than
/// <see cref="DiscoveryReviewNotificationsOptions.MaxAge"/>. Each report is claimed (ETag-guarded
/// <c>overdueAlertedAt</c>) BEFORE the push: at-most-once, a crash or failed push loses that alert and never repeats it.
/// Log message prefixes ("Discovery review overdue sweep") are stable: App Insights keys off them.
/// </summary>
public class DiscoveryReviewOverdueSweeper(
    IDiscoveryResultsRepository discoveryResultsRepository,
    IDiscoveryScheduleProvider discoveryScheduleProvider,
    INotificationPublisher notificationPublisher,
    IOptions<DiscoveryReviewNotificationsOptions> options,
    TimeProvider timeProvider,
    ILogger<DiscoveryReviewOverdueSweeper> logger) : IDiscoveryReviewOverdueSweeper
{
    public async Task<int> Sweep(CancellationToken cancellationToken)
    {
        try
        {
            var settings = options.Value;
            if (!settings.OverdueEnabled)
            {
                return 0;
            }

            if (!(await discoveryScheduleProvider.GetAsync(cancellationToken)).Enabled)
            {
                logger.LogInformation("Discovery review overdue sweep skipped. DiscoveryScheduleConfig.enabled=false.");
                return 0;
            }

            var now = timeProvider.GetUtcNow().UtcDateTime;
            var overdueAfter = settings.EffectiveOverdueAfter;
            var candidates = await discoveryResultsRepository.GetOverdueUnprocessedIds(
                now - overdueAfter, now - settings.EffectiveMaxAge, cancellationToken);

            var claimed = 0;
            foreach (var id in candidates)
            {
                try
                {
                    if (await discoveryResultsRepository.TryMarkOverdueAlerted(id, now, cancellationToken))
                    {
                        claimed++;
                    }
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Discovery review overdue sweep failed to claim report '{DocumentId}'.", id);
                }
            }

            if (claimed == 0)
            {
                logger.LogInformation("Discovery review overdue sweep found no overdue reports to alert.");
                return 0;
            }

            await Push(new DiscoveryReviewOverdueNotification(claimed, overdueAfter), settings.EffectivePushTimeout);
            return claimed;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Discovery review overdue sweep failed.");
            return 0;
        }
    }

    private async Task Push(DiscoveryReviewOverdueNotification notification, TimeSpan timeout)
    {
        var send = notificationPublisher.SendDiscoveryReviewOverdueNotification(notification);
        try
        {
            await send.WaitAsync(timeout);
            logger.LogInformation("Discovery review overdue sweep alerted {Reports} report(s) in one push.",
                notification.NumberOfReports);
        }
        catch (TimeoutException)
        {
            // The send is abandoned, not cancelled: observe its eventual outcome so a late fault is never unobserved.
            _ = send.ContinueWith(
                t => logger.LogWarning(t.Exception, "Discovery review overdue sweep push failed after timeout."),
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            logger.LogWarning(
                "Discovery review overdue sweep push failed: timed out after {Timeout}; {Reports} report(s) were claimed and will not be re-alerted.",
                timeout, notification.NumberOfReports);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex,
                "Discovery review overdue sweep push failed; {Reports} report(s) were claimed and will not be re-alerted.",
                notification.NumberOfReports);
        }
    }
}
