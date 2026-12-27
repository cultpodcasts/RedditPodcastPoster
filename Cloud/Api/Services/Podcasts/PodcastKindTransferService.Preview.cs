using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Api.Models;
using Api.Services.Catalogue;
using RedditPodcastPoster.CloudflareRedirect.Models;
using RedditPodcastPoster.Configuration.Options;
using RedditPodcastPoster.EntitySearchIndexer;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.EntitySearchIndexer.Extensions;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.YouTube.Playlist;
using RedditPodcastPoster.Search.Models;
using Api.Services.YouTube;
using Api.Dtos;

namespace Api.Services.Podcasts;

public partial class PodcastKindTransferService
{
    public async Task<PodcastKindTransferPreviewResponse?> PreviewAsync(
        Guid podcastId,
        CatalogueParentKind targetKind,
        CancellationToken cancellationToken)
    {
        try
        {
            if (await PodcastKindTransferInProgress.Find(lockStore, jobStore, podcastId, UtcNow()) is not null)
            {
                return new PodcastKindTransferPreviewResponse
                {
                    PodcastId = podcastId, TargetKind = targetKind.ToString(),
                    Error = "A transfer of this podcast is already running"
                };
            }

            if (await PodcastMergeClaim.IsHeld(mergeLocks, podcastId, UtcNow()))
            {
                return new PodcastKindTransferPreviewResponse
                {
                    PodcastId = podcastId, TargetKind = targetKind.ToString(),
                    Error = "This podcast is being merged"
                };
            }

            var snapshot = await ReadSnapshot(podcastId, cancellationToken);
            var refusal = await CheckBeforeWriting(podcastId, targetKind, null, snapshot, cancellationToken);
            return new PodcastKindTransferPreviewResponse
            {
                PodcastId = podcastId,
                PodcastName = snapshot.Podcast?.Name,
                TargetKind = targetKind.ToString(),
                WouldBeAccepted = refusal is null,
                Error = refusal is null ? null : refusal.Error ?? Reason(refusal.Status),
                Code = refusal?.Code,
                EpisodeCount = snapshot.Episodes.Count,
                ResumesEarlierTransfer = refusal is null && (targetKind == CatalogueParentKind.TvShow
                    ? snapshot.ExistingTvShow is not null
                    : snapshot.ExistingNewsOrganisation is not null)
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "{method}: Failed to preview a kind transfer of podcast '{podcastId}'.",
                nameof(PreviewAsync), podcastId);
            return null;
        }
    }

    private static string Reason(PodcastKindTransferStatus status) =>
        status switch
        {
            PodcastKindTransferStatus.NotFound => "Podcast not found",
            PodcastKindTransferStatus.Conflict => "A parent of another kind, or an already transferred one, has this id",
            _ => "The transfer would be refused"
        };
}
