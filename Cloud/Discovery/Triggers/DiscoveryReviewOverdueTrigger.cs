using Discovery.Services;
using Microsoft.Azure.Functions.Worker;

namespace Discovery.Triggers;

/// <summary>
/// #1782: every 5 minutes, push once for discovery reports still Unprocessed (no AI review) after the overdue threshold.
/// Off unless <c>discoveryReviewNotifications:OverdueEnabled</c> is true. Disable switch:
/// <c>AzureWebJobs.DiscoveryReviewOverdue.Disabled</c>. No RunOnStartup: a restart must not alert.
/// </summary>
public class DiscoveryReviewOverdueTrigger(IDiscoveryReviewOverdueSweeper sweeper)
{
    public const string FunctionName = "DiscoveryReviewOverdue";
    public const string Schedule = "0 */5 * * * *";

    [Function(FunctionName)]
    public async Task Run([TimerTrigger(Schedule)] TimerInfo timer, CancellationToken cancellationToken) =>
        await sweeper.Sweep(cancellationToken);
}
