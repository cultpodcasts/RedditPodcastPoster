using Api.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Indexing.Models;
using RedditPodcastPoster.Indexing.Services;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace Api.Services.Podcasts;

/// <summary>
/// TEMPORARY (#1842, part of #1668): see <see cref="IPodcastBacklogConfirmSyncShim"/>. Removal condition:
/// <see cref="BacklogConfirmSyncShimRules.RemovalCondition"/> (ticket <see cref="BacklogConfirmSyncShimRules.RemovalTicket"/>).
/// <para>
/// Design: the inline path is bounded by construction. It only runs for a live preview hand-off whose header says it holds
/// at most <see cref="BacklogConfirmSyncShimOptions.MaxEpisodes"/> episodes, and it always requires that hand-off, so it
/// never walks the catalogue. It creates no job document and takes no lease of its own (<c>Indexer.Index</c> holds the
/// per-podcast lease only for the duration of the call and releases it on success, failure and timeout), so nothing can
/// be orphaned. Every case it cannot answer exactly as before returns null, which sends the request down the unchanged
/// durable-job path (202, or its 409 / 400 / 404), including an inline run cut off by the on-demand budget.
/// </para>
/// </summary>
public class PodcastBacklogConfirmSyncShim(
    IIndexer indexer,
    IBacklogConfirmJobStore jobStore,
    IIndexPreviewHandoffStore handoffStore,
    IEpisodeSearchIndexerService searchIndexerService,
    IOptions<BacklogConfirmSyncShimOptions> options,
    TimeProvider timeProvider,
    ILogger<PodcastBacklogConfirmSyncShim> logger) : IPodcastBacklogConfirmSyncShim
{
    private const string Prefix = BacklogConfirmSyncShimRules.LogPrefix;

    public async Task<PodcastIndexResult?> TryRunAsync(
        PodcastBacklogIndexRequest request,
        CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            return Aside(request, "shim-disabled");
        }

        if (request.PreferRespondAsync)
        {
            return Aside(request, "prefer-respond-async");
        }

        var target = await indexer.ResolveTarget(request.PodcastName);
        if (target.PodcastId is not { } podcastId)
        {
            return Aside(request, "podcast-not-resolved");
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var existing = await jobStore.Get(podcastId, cancellationToken);
        if (existing is { Phase: BacklogConfirmJobPhase.Queued or BacklogConfirmJobPhase.Running } &&
            !BacklogConfirmJobRules.IsStale(existing, now))
        {
            return Aside(request, "job-in-progress");
        }

        var header = await handoffStore.Peek(podcastId, now, cancellationToken);
        if (header is null)
        {
            return Aside(request, "no-live-preview");
        }

        var max = settings.EffectiveMaxEpisodes;
        if (header.EpisodeCount > max)
        {
            return Aside(request, $"over-threshold episodes={header.EpisodeCount} max={max}");
        }

        logger.LogWarning(
            Prefix + " running inline (deprecated synchronous confirm) podcast-id='{PodcastId}' podcast-name='{PodcastName}' episodes='{Episodes}' max='{Max}' require-preview='{RequirePreview}'.",
            podcastId, request.PodcastName, header.EpisodeCount, max, request.RequirePreview);

        IndexResponse response;
        try
        {
            // Always require the hand-off: a bounded inline run must never fall back to a catalogue walk.
            response = await indexer.Index(podcastId, CuratorIndexingContext.CreateBacklog(requirePreview: true));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, Prefix + " inline run failed podcast-id='{PodcastId}'.", podcastId);
            return new PodcastIndexResult(PodcastIndexStatus.Failed);
        }

        switch (response.IndexStatus)
        {
            case IndexStatus.Performed:
                var searchIndexer = await PushToSearch(podcastId, response, cancellationToken);
                return new PodcastIndexResult(PodcastIndexStatus.Ok, response, searchIndexer);
            case IndexStatus.AlreadyRunning:
                return new PodcastIndexResult(PodcastIndexStatus.AlreadyRunning, response);
            case IndexStatus.PreviewExpired:
                // Only a confirm of a preview promised a live hand-off (409); a direct confirm takes the job path.
                return request.RequirePreview
                    ? new PodcastIndexResult(PodcastIndexStatus.PreviewExpired, response)
                    : Aside(request, "handoff-lost");
            case IndexStatus.TimedOut:
                // Nothing was saved and the hand-off is kept: the job path imports it in batches instead of a 504.
                return Aside(request, "inline-timed-out");
            case IndexStatus.NotFound:
                return new PodcastIndexResult(PodcastIndexStatus.NotFound, response);
            default:
                return new PodcastIndexResult(PodcastIndexStatus.BadRequest, response);
        }
    }

    private PodcastIndexResult? Aside(PodcastBacklogIndexRequest request, string reason)
    {
        logger.LogWarning(
            Prefix + " stepping aside to the durable job path reason='{Reason}' podcast-name='{PodcastName}'.",
            reason, request.PodcastName);
        return null;
    }

    private async Task<RedditPodcastPoster.EntitySearchIndexer.Models.EntitySearchIndexerResponse?> PushToSearch(
        Guid podcastId,
        IndexResponse response,
        CancellationToken cancellationToken)
    {
        var ids = response.UpdatedEpisodes?.Select(x => x.Episode.Id).Distinct().ToArray() ?? [];
        try
        {
            return await searchIndexerService.IndexEpisodes(ids, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Search is refreshed by the pull indexer too; a push failure must not turn saved episodes into a 500.
            logger.LogWarning(
                ex, Prefix + " search push failed podcast-id='{PodcastId}' episodes='{Episodes}'.", podcastId, ids.Length);
            return null;
        }
    }
}
