using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Abstractions.Extensions;
using RedditPodcastPoster.PodcastServices.YouTube.ChannelSnippets;
using RedditPodcastPoster.PodcastServices.YouTube.ChannelVideos;
using RedditPodcastPoster.PodcastServices.YouTube.Exceptions;
using RedditPodcastPoster.PodcastServices.YouTube.Extensions;
using RedditPodcastPoster.PodcastServices.YouTube.Models;
using RedditPodcastPoster.PodcastServices.YouTube.Playlist;
using RedditPodcastPoster.PodcastServices.YouTube.Services;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.PodcastServices.YouTube.Resolvers;

public class YouTubeItemResolver(
    ICachedTolerantYouTubeChannelVideoSnippetsService youTubeChannelVideoSnippetsService,
    ICachedTolerantYouTubePlaylistService youTubePlaylistService,
    IYouTubeChannelVideosService youTubeChannelVideosService,
    IYouTubeChannelVideoRetrievalPolicy youTubeChannelVideoRetrievalPolicy,
    IYouTubeSearchResultFinder searchResultFinder,
    IPlaylistItemFinder playlistItemFinder,
    IEpisodeRepository episodeRepository,
    ILogger<YouTubeItemResolver> logger)
    : IYouTubeItemResolver
{
    public async Task<FindEpisodeResponse?> FindEpisode(EnrichmentRequest request, IndexingContext indexingContext)
    {
        var youTubePublishingDelay = request.Podcast.YouTubePublishingDelay();
        if (youTubePublishingDelay < TimeSpan.Zero)
        {
            indexingContext = new IndexingContext(
                request.Episode.HasAccurateReleaseTime()
                    ? request.Episode.ReleaseUtc.Add(youTubePublishingDelay)
                    : DateTime.UtcNow.Add(youTubePublishingDelay),
                indexingContext.IndexSpotify,
                indexingContext.SkipYouTubeUrlResolving,
                indexingContext.SkipSpotifyUrlResolving,
                indexingContext.SkipExpensiveYouTubeQueries,
                indexingContext.SkipPodcastDiscovery,
                indexingContext.SkipExpensiveSpotifyQueries,
                indexingContext.SkipShortEpisodes);
        }

        if (!string.IsNullOrWhiteSpace(request.Podcast.YouTubePlaylistId))
        {
            return await GetPlaylistVideos(request, indexingContext, youTubePublishingDelay);
        }

        return await GetChannelVideos(request, indexingContext, youTubePublishingDelay);
    }

    private async Task<FindEpisodeResponse?> GetPlaylistVideos(EnrichmentRequest request,
        IndexingContext indexingContext, TimeSpan youTubePublishingDelay)
    {
        var playlistId = new YouTubePlaylistId(request.Podcast.YouTubePlaylistId, YouTubePlaylistIdSource.PodcastEntity, request.Podcast.Id.ToString());
        var latestPlaylistItems = await youTubePlaylistService.GetPlaylistVideoSnippets(
            playlistId,
            indexingContext, true,
            request.Podcast.YouTubePlaylistOrder);
        if (latestPlaylistItems.Result == null)
        {
            if (latestPlaylistItems.Failure != null)
            {
                logger.LogPlaylistFetchFailure(request.Podcast, latestPlaylistItems.Failure, playlistId);
            }

            return null;
        }

        if (latestPlaylistItems.Result.Any())
        {
            if (indexingContext.ReleasedSince.HasValue)
            {
                logger.LogInformation(
                    "{method} Retrieved {count} items published on YouTube since '{releasedSince:R}'",
                    nameof(GetPlaylistVideos), latestPlaylistItems.Result.Count, indexingContext.ReleasedSince.Value);
            }
            else
            {
                logger.LogInformation(
                    "{method} Retrieved {count} items published on YouTube. {releasedSince} is Null.",
                    nameof(GetPlaylistVideos), latestPlaylistItems.Result.Count, nameof(indexingContext.ReleasedSince));
            }

            var matchedYouTubeVideo = await playlistItemFinder.FindMatchingYouTubeVideo(
                request.Episode,
                await ExcludeOwned(request, latestPlaylistItems.Result, x => x.GetVideoId()),
                youTubePublishingDelay,
                indexingContext,
                request.Podcast);
            return matchedYouTubeVideo;
        }

        return new FindEpisodeResponse();
    }

    private async Task<FindEpisodeResponse?> GetChannelVideos(
        EnrichmentRequest request, IndexingContext indexingContext, TimeSpan youTubePublishingDelay)
    {
        var uploadsPlaylistReason = youTubeChannelVideoRetrievalPolicy.GetUploadsPlaylistReason(request.Podcast);
        if (uploadsPlaylistReason != null)
        {
            logger.LogInformation(
                "Using channel uploads playlist for channel-id '{ChannelId}' ({Reason}).",
                request.Podcast.YouTubeChannelId, uploadsPlaylistReason);
            return await GetChannelUploadsPlaylistVideos(request, indexingContext, youTubePublishingDelay);
        }

        try
        {
            var searchListResponse =
                await youTubeChannelVideoSnippetsService.GetLatestChannelVideoSnippets(
                    new YouTubeChannelId(request.Podcast.YouTubeChannelId), indexingContext);
            if (searchListResponse == null)
            {
                return null;
            }

            if (searchListResponse.Any())
            {
                LogRetrievedCount(nameof(GetChannelVideos), searchListResponse.Count, indexingContext);
            }

            return await searchResultFinder.FindMatchingYouTubeVideo(
                request.Episode,
                await ExcludeOwned(request, searchListResponse, x => x.Id?.VideoId),
                youTubePublishingDelay,
                indexingContext,
                request.Podcast);
        }
        catch (YouTubeChannelSearchForbiddenException ex)
        {
            logger.LogInformation(ex,
                "Search.List is not permitted for channel-id '{ChannelId}'; falling back to channel uploads playlist.",
                request.Podcast.YouTubeChannelId);
            request.Podcast.YouTubeChannelSearchForbidden = true;
            return await GetChannelUploadsPlaylistVideos(request, indexingContext, youTubePublishingDelay);
        }
    }

    private async Task<FindEpisodeResponse?> GetChannelUploadsPlaylistVideos(
        EnrichmentRequest request, IndexingContext indexingContext, TimeSpan youTubePublishingDelay)
    {
        var channelVideosResponse = await youTubeChannelVideosService.GetChannelVideos(
            new YouTubeChannelId(request.Podcast.YouTubeChannelId), indexingContext);
        if (channelVideosResponse.PlaylistItems == null)
        {
            if (channelVideosResponse.Failure != null)
            {
                logger.LogPlaylistFetchFailure(request.Podcast, channelVideosResponse.Failure,
                    new YouTubePlaylistId(
                        channelVideosResponse.Channel?.ContentDetails?.RelatedPlaylists?.Uploads ?? string.Empty,
                        YouTubePlaylistIdSource.ChannelUploads,
                        request.Podcast.YouTubeChannelId));
            }

            return null;
        }

        var playlistItems = channelVideosResponse.PlaylistItems.ForEpisodeMatching(indexingContext);
        if (playlistItems.Any())
        {
            LogRetrievedCount(nameof(GetChannelUploadsPlaylistVideos), playlistItems.Count, indexingContext);
        }

        return await playlistItemFinder.FindMatchingYouTubeVideo(
            request.Episode,
            await ExcludeOwned(request, playlistItems, x => x.GetVideoId()),
            youTubePublishingDelay,
            indexingContext,
            request.Podcast);
    }

    // One scoped resolver serves a whole enrichment pass, so the stored ids of a podcast are read once and reused
    // for every episode enriched in that pass (#1675). A faulted read is dropped so the next call retries it.
    private readonly ConcurrentDictionary<Guid, Task<IReadOnlyList<StoredYouTubeId>>> _storedYouTubeIds = new();

    private readonly record struct StoredYouTubeId(Guid EpisodeId, string YouTubeId);

    /// <summary>
    /// Every YouTube id carried by another live episode of the podcast: the podcast's stored ids (an id-only,
    /// partition-pinned projection of non-removed episodes, cached per podcast for this resolver's lifetime) plus the
    /// request's own episodes, read live on every call because they may hold ids attached earlier in the same pass
    /// (#1675). Each id is the nested <c>ids.youtube</c>, falling back to the video id in <c>services.youtube.url</c> for a pre-backfill row (#1824).
    /// </summary>
    private async Task<IReadOnlySet<string>> GetYouTubeIdsOwnedByOtherEpisodes(EnrichmentRequest request)
    {
        var owned = YouTubeEpisodeCandidateFilter.OwnedByOtherEpisodes(request.Episode, request.Episodes);
        foreach (var stored in await GetStoredYouTubeIds(request.Podcast.Id))
        {
            if (stored.EpisodeId != request.Episode.Id)
            {
                owned.Add(stored.YouTubeId);
            }
        }

        return owned;
    }

    private async Task<IReadOnlyList<StoredYouTubeId>> GetStoredYouTubeIds(Guid podcastId)
    {
        var read = _storedYouTubeIds.GetOrAdd(podcastId, ReadStoredYouTubeIds);
        try
        {
            return await read;
        }
        catch
        {
            _storedYouTubeIds.TryRemove(new KeyValuePair<Guid, Task<IReadOnlyList<StoredYouTubeId>>>(podcastId, read));
            throw;
        }
    }

    private async Task<IReadOnlyList<StoredYouTubeId>> ReadStoredYouTubeIds(Guid podcastId)
    {
        var stored = new List<StoredYouTubeId>();
        await foreach (var row in episodeRepository.GetByPodcastId(
                           podcastId,
                           x => !x.Removed,
                           x => new EpisodeYouTubeIdsRow { Id = x.Id, Ids = x.Ids, Services = x.Services }))
        {
            // ids.youtube wins; a pre-backfill row with only services.youtube.url is read through its url (#1824).
            var youTubeId = RedditPodcastPoster.Models.Episodes.EpisodeServicePresence.YouTubeEpisodeId(
                new RedditPodcastPoster.Models.Episodes.Episode { Ids = row.Ids, Services = row.Services });
            if (!string.IsNullOrWhiteSpace(youTubeId))
            {
                stored.Add(new StoredYouTubeId(row.Id, youTubeId));
            }
        }

        return stored;
    }

    /// <summary>
    /// One YouTube video is one episode: a video another live episode of the podcast already carries is not a
    /// candidate (#1675). With no candidates there is nothing to exclude and nothing is read.
    /// </summary>
    private async Task<IList<T>> ExcludeOwned<T>(
        EnrichmentRequest request, IList<T> candidates, Func<T, string?> videoIdOf)
    {
        if (candidates.Count == 0)
        {
            return candidates;
        }

        var owned = await GetYouTubeIdsOwnedByOtherEpisodes(request);
        var remaining = YouTubeEpisodeCandidateFilter.ExcludeOwned(owned, candidates, videoIdOf);
        if (remaining.Count != candidates.Count)
        {
            logger.LogInformation(
                "Excluded {count} YouTube video(s) already attached to other episodes of podcast-id '{podcastId}' when enriching episode-id '{episodeId}'.",
                candidates.Count - remaining.Count, request.Podcast.Id, request.Episode.Id);
        }

        return remaining;
    }

    private void LogRetrievedCount(string method, int count, IndexingContext indexingContext)
    {
        if (indexingContext.ReleasedSince.HasValue)
        {
            logger.LogInformation(
                "{method} Retrieved {count} items published on YouTube since '{releasedSince:R}'",
                method, count, indexingContext.ReleasedSince.Value);
        }
        else
        {
            logger.LogInformation(
                "{method} Retrieved {count} items published on YouTube. {releasedSince} is Null.",
                method, count, nameof(indexingContext.ReleasedSince));
        }
    }
}
