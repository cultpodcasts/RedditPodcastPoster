using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.ContentPublisher.Publishers;

namespace Indexer.Triggers;

public class SitemapPublishTrigger(
    ISitemapPublisher sitemapPublisher,
    ILogger<SitemapPublishTrigger> logger)
{
    /// <summary>NCRONTAB (six fields): Sunday 07:37 UTC, 30 minutes after <c>SearchSuggestionsPublish</c> (07:07).</summary>
    public const string Schedule = "0 37 7 * * 0";

    /// <summary>
    /// Weekly refresh of the hubs-only sitemap on R2 (Sunday 07:37 UTC; #1771).
    /// Failures throw so AppRequests records Success=false and exceptions appear in telemetry.
    /// </summary>
    [Function("SitemapPublish")]
    public async Task Run(
        [TimerTrigger(Schedule
#if DEBUG
            , RunOnStartup = false
#endif
        )]
        TimerInfo timerInfo,
        CancellationToken cancellationToken)
    {
        logger.LogInformation(
            "SitemapPublish initiated. ScheduleStatus.Next: '{Next}'.",
            timerInfo.ScheduleStatus?.Next);

        await sitemapPublisher.PublishSitemap(cancellationToken);

        logger.LogInformation("SitemapPublish completed successfully.");
    }
}
