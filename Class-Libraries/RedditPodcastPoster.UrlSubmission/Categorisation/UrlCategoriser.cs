using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Apple;
using RedditPodcastPoster.PodcastServices.Apple.Categorisers;
using RedditPodcastPoster.PodcastServices.Spotify;
using RedditPodcastPoster.PodcastServices.Spotify.Categorisers;
using RedditPodcastPoster.PodcastServices.YouTube;
using RedditPodcastPoster.PodcastServices.YouTube.Services;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.PodcastServices.Abstractions.Categorisers;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;

namespace RedditPodcastPoster.UrlSubmission.Categorisation;

public class UrlCategoriser(
    ISpotifyUrlCategoriser spotifyUrlCategoriser,
    IAppleUrlCategoriser appleUrlCategoriser,
    IYouTubeUrlCategoriser youTubeUrlCategoriser,
    IEpisodeRepository episodeRepository,
    INonPodcastServiceCategoriser nonPodcastServiceCategoriser,
    INonPodcastServiceAdapterResolver nonPodcastServiceAdapterResolver,
    ILogger<UrlCategoriser> logger)
    : IUrlCategoriser
{
    public Task<CategorisedItem> Categorise(
        Podcast? podcast,
        Uri url,
        IndexingContext indexingContext,
        bool matchOtherServices,
        NonPodcastServiceItemMetaData? prefetchedMeta = null,
        bool forceMetaExtract = false) =>
        CategoriseCore(podcast, null, url, indexingContext, matchOtherServices, prefetchedMeta, forceMetaExtract);

    public Task<CategorisedItem> Categorise(
        Podcast podcast,
        IReadOnlyList<Episode> knownEpisodes,
        Uri url,
        IndexingContext indexingContext,
        bool matchOtherServices,
        NonPodcastServiceItemMetaData? prefetchedMeta,
        bool forceMetaExtract) =>
        CategoriseCore(podcast, knownEpisodes, url, indexingContext, matchOtherServices, prefetchedMeta,
            forceMetaExtract);

    private async Task<CategorisedItem> CategoriseCore(
        Podcast? podcast,
        IReadOnlyList<Episode>? knownEpisodes,
        Uri url,
        IndexingContext indexingContext,
        bool matchOtherServices,
        NonPodcastServiceItemMetaData? prefetchedMeta,
        bool forceMetaExtract)
    {
        CategorisedSpotifyItem? resolvedSpotifyItem = null;
        CategorisedAppleItem? resolvedAppleItem = null;
        CategorisedYouTubeItem? resolvedYouTubeItem = null;
        ResolvedNonPodcastServiceItem? resolvedNonPodcastServiceItem = null;
        PodcastServiceSearchCriteria? criteria = null;
        Service authority = 0;

        Episode? matchingEpisode = null;
        List<Episode> episodes = [];
        if (knownEpisodes != null)
        {
            episodes = [.. knownEpisodes];
        }
        else if (podcast != null)
        {
            episodes = await SlowStepTimer.Run(logger, "episodes-load",
                () => episodeRepository.GetByPodcastId(podcast.Id).ToListAsync().AsTask());
        }

        if (SpotifyPodcastServiceMatcher.IsMatch(url))
        {
            resolvedSpotifyItem = PlatformResolvedItemMappers.FromPlatform(
                await SlowStepTimer.Run(logger, "spotify-resolve-url",
                    () => spotifyUrlCategoriser.Resolve(podcast, episodes, url, indexingContext)));
            matchingEpisode = episodes.SingleOrDefault(x =>
                EpisodeServicePresence.TryGetUrl(x, ServiceKeys.Spotify) == url ||
                EpisodeServicePresence.SpotifyEpisodeId(x) == resolvedSpotifyItem.EpisodeId);
            criteria = resolvedSpotifyItem.ToPodcastServiceSearchCriteria();
            authority = Service.Spotify;
        }
        else if (ApplePodcastServiceMatcher.IsMatch(url))
        {
            resolvedAppleItem = PlatformResolvedItemMappers.FromPlatform(
                await SlowStepTimer.Run(logger, "apple-resolve-url",
                    () => appleUrlCategoriser.Resolve(podcast, episodes, url, indexingContext)));
            criteria = resolvedAppleItem.ToPodcastServiceSearchCriteria();
            matchingEpisode =
                episodes.SingleOrDefault(x =>
                    EpisodeServicePresence.TryGetUrl(x, ServiceKeys.Apple) == url ||
                    EpisodeServicePresence.AppleEpisodeId(x) == resolvedAppleItem.EpisodeId);
            authority = Service.Apple;
        }
        else if (YouTubePodcastServiceMatcher.IsMatch(url))
        {
            var youTubePlatform = await SlowStepTimer.Run(logger, "youtube-resolve-url",
                () => youTubeUrlCategoriser.Resolve(podcast, episodes, url, indexingContext));
            if (youTubePlatform != null)
            {
                resolvedYouTubeItem = PlatformResolvedItemMappers.FromPlatform(youTubePlatform);
                criteria = resolvedYouTubeItem.ToPodcastServiceSearchCriteria();
                matchingEpisode = episodes.SingleOrDefault(x =>
                    EpisodeServicePresence.TryGetUrl(x, ServiceKeys.YouTube) == url ||
                    EpisodeServicePresence.YouTubeEpisodeId(x) == resolvedYouTubeItem.EpisodeId);
                authority = Service.YouTube;
            }
        }
        else if (nonPodcastServiceAdapterResolver.ForSubmit(url) != null)
        {
            resolvedNonPodcastServiceItem =
                await SlowStepTimer.Run(logger, "non-podcast-resolve-url", () =>
                    nonPodcastServiceCategoriser.Resolve(
                        podcast,
                        url,
                        indexingContext,
                        prefetchedMeta,
                        forceMetaExtract));
            if (resolvedNonPodcastServiceItem != null)
            {
                authority = Service.Other;
            }
        }
        else
        {
            throw new InvalidOperationException($"Could not match url '{url}' to a service.");
        }

        if (criteria != null)
        {
            if (matchOtherServices)
            {
                if (resolvedSpotifyItem == null && !SpotifyPodcastServiceMatcher.IsMatch(url) &&
                    (matchingEpisode is null ||
                     string.IsNullOrWhiteSpace(EpisodeServicePresence.SpotifyEpisodeId(matchingEpisode)) ||
                     EpisodeServicePresence.TryGetUrl(matchingEpisode, ServiceKeys.Spotify) == null ||
                     string.IsNullOrWhiteSpace(podcast?.SpotifyId)))
                {
                    if (authority == Service.Apple)
                    {
                        indexingContext = indexingContext with { ReleasedSince = criteria.Release.AddDays(-1) };
                    }
                    else if (authority == Service.YouTube)
                    {
                        indexingContext = WithYouTubeAudioReleasedSince(indexingContext, podcast, criteria.Release);
                    }

                    var spotifyPlatform =
                        await SlowStepTimer.Run(logger, "spotify-match-other-service",
                            () => spotifyUrlCategoriser.Resolve(criteria, podcast, indexingContext));
                    if (spotifyPlatform != null)
                    {
                        resolvedSpotifyItem = PlatformResolvedItemMappers.FromPlatform(spotifyPlatform);
                        criteria = criteria.Merge(resolvedSpotifyItem);
                    }
                }

                if (resolvedAppleItem == null && !ApplePodcastServiceMatcher.IsMatch(url) &&
                    (matchingEpisode is null ||
                     EpisodeServicePresence.AppleEpisodeId(matchingEpisode) == null ||
                     EpisodeServicePresence.TryGetUrl(matchingEpisode, ServiceKeys.Apple) == null ||
                     podcast?.AppleId == null))
                {
                    if (authority == Service.Spotify)
                    {
                        indexingContext = indexingContext with
                        {
                            ReleasedSince = criteria.Release.AddDays(-1)
                        };
                        if (resolvedSpotifyItem != null)
                        {
                            criteria = criteria with
                            {
                                Publisher = resolvedSpotifyItem.Publisher ?? string.Empty
                            };
                        }
                    }
                    else if (authority == Service.YouTube)
                    {
                        indexingContext = WithYouTubeAudioReleasedSince(indexingContext, podcast, criteria.Release);
                    }

                    var applePlatform = await SlowStepTimer.Run(logger, "apple-match-other-service",
                        () => appleUrlCategoriser.Resolve(criteria, podcast, indexingContext));
                    if (applePlatform != null)
                    {
                        resolvedAppleItem = PlatformResolvedItemMappers.FromPlatform(applePlatform);
                        criteria = criteria.Merge(resolvedAppleItem);
                    }
                }

                if (resolvedYouTubeItem == null && !YouTubePodcastServiceMatcher.IsMatch(url) &&
                    (matchingEpisode is null ||
                     string.IsNullOrWhiteSpace(EpisodeServicePresence.YouTubeEpisodeId(matchingEpisode)) ||
                     EpisodeServicePresence.TryGetUrl(matchingEpisode, ServiceKeys.YouTube) == null ||
                     string.IsNullOrWhiteSpace(podcast?.YouTubeChannelId)))
                {
                    if (authority is Service.Spotify or Service.Apple && podcast != null)
                    {
                        indexingContext = indexingContext with
                        {
                            ReleasedSince = criteria.Release.Add(podcast.YouTubePublishingDelay())
                        };
                    }

                    var youTubePlatform =
                        await SlowStepTimer.Run(logger, "youtube-match-other-service",
                            () => youTubeUrlCategoriser.Resolve(criteria, podcast, episodes, indexingContext));
                    if (youTubePlatform != null)
                    {
                        resolvedYouTubeItem = PlatformResolvedItemMappers.FromPlatform(youTubePlatform);
                        criteria = criteria.Merge(resolvedYouTubeItem);
                    }
                }
            }

            return new CategorisedItem(
                podcast,
                episodes,
                matchingEpisode,
                resolvedSpotifyItem,
                resolvedAppleItem,
                resolvedYouTubeItem,
                resolvedNonPodcastServiceItem,
                authority);
        }

        if (resolvedNonPodcastServiceItem != null)
        {
            return new CategorisedItem(
                resolvedNonPodcastServiceItem.Podcast,
                episodes,
                resolvedNonPodcastServiceItem.Episode,
                null,
                null,
                null,
                resolvedNonPodcastServiceItem,
                Service.Other);
        }

        if (!indexingContext.SkipYouTubeUrlResolving)
        {
            throw new InvalidOperationException($"Could not find episode with url '{url}'.");
        }

        throw new InvalidOperationException($"Unable to handle url '{url}'.");
    }

    /// <summary>
    /// Audio catalogues lag YouTube. This value is a floor for Apple and any other catalogue walk that
    /// keeps paging while the newest-first tail is still on or after <see cref="IndexingContext.ReleasedSince"/>.
    /// Spotify episode matching does not read it; that match is the title-search band. There is no Apple ceiling here.
    /// </summary>
    private static IndexingContext WithYouTubeAudioReleasedSince(
        IndexingContext indexingContext,
        Podcast? podcast,
        DateTime youTubeRelease)
    {
        var delay = podcast == null
            ? Constants.DefaultMatchingPodcastYouTubePublishingDelay
            : podcast.YouTubePublishingDelay();
        return indexingContext with { ReleasedSince = youTubeRelease.Subtract(delay) };
    }
}
