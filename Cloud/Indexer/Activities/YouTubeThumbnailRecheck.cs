using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using Azure.Diagnostics;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.Thumbnails;
using RedditPodcastPoster.Persistence.Diagnostics;

namespace Indexer.Activities;

/// <summary>
/// Re-checks recently released episodes whose stored YouTube image is <c>maxresdefault</c> / <c>hq720</c>
/// and replaces any YouTube has since withdrawn. Runs after the recent candidates load and before
/// posting, so social cards built later in the run use the replacement.
/// </summary>
public class YouTubeThumbnailRecheck(
    IRecentYouTubeThumbnailRechecker rechecker,
    IMemoryProbeOrchestrator memoryProbeOrchestrator,
    ILogger<YouTubeThumbnailRecheck> logger)
{
    [Function(nameof(YouTubeThumbnailRecheck))]
    public async Task<IndexerContext> Run(
        [ActivityTrigger] IndexerContext indexerContext,
        FunctionContext functionContext)
    {
        var memoryProbe = memoryProbeOrchestrator.Start(nameof(YouTubeThumbnailRecheck));
        using var writes = PlayableWriteProbe.Begin(nameof(YouTubeThumbnailRecheck), logger);
        logger.LogInformation(
            "{YouTubeThumbnailRecheckName} initiated. task-activity-context-instance-id: '{ContextInstanceId}'.",
            nameof(YouTubeThumbnailRecheck), functionContext.InvocationId);

        if (indexerContext.RecentEpisodeCandidates is not { Length: > 0 } candidates)
        {
            logger.LogInformation("{YouTubeThumbnailRecheckName}: no recent episode candidates.",
                nameof(YouTubeThumbnailRecheck));
            memoryProbe.End();
            return indexerContext;
        }

        try
        {
            var result = await rechecker.Recheck(candidates, ToIndexingContext(indexerContext));
            logger.LogInformation(
                "{YouTubeThumbnailRecheckName} summary. duration-ms='{DurationMs}' candidates='{Candidates}' eligible='{Eligible}' probed='{Probed}' still-usable='{StillUsable}' replaced='{Replaced}' unresolved='{Unresolved}' failed='{Failed}' deferred='{Deferred}' cursor-episode-id='{CursorEpisodeId}' cursor-release='{CursorRelease:O}'.",
                nameof(YouTubeThumbnailRecheck), (long)result.Duration.TotalMilliseconds, candidates.Length,
                result.Eligible, result.Probed, result.StillUsable, result.Replaced, result.Unresolved, result.Failed,
                result.DeferredOverBudget, result.CursorEpisodeId, result.CursorReleaseUtc);
        }
        catch (Exception ex)
        {
            // Best effort: a failed re-check must not block posting or publishing.
            logger.LogError(ex, "{YouTubeThumbnailRecheckName} failed.", nameof(YouTubeThumbnailRecheck));
            memoryProbe.End(false, ex.GetType().Name);
            return indexerContext;
        }

        memoryProbe.End();
        return indexerContext;
    }

    /// <summary>
    /// Re-resolving needs a YouTube API call, so the re-check only runs when this run's index passes
    /// resolved YouTube without error.
    /// </summary>
    public static IndexingContext ToIndexingContext(IndexerContext indexerContext) =>
        new(SkipYouTubeUrlResolving:
            indexerContext.SkipYouTubeUrlResolving != false || indexerContext.YouTubeError == true);
}
