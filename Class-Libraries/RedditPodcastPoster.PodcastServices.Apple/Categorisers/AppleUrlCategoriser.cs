using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Episodes;
using RedditPodcastPoster.Episodes.Matching;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Abstractions.Extensions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.Apple.Extensions;
using RedditPodcastPoster.PodcastServices.Apple.Factories;
using RedditPodcastPoster.PodcastServices.Apple.Models;
using RedditPodcastPoster.PodcastServices.Apple.Resolvers;

namespace RedditPodcastPoster.PodcastServices.Apple.Categorisers;

public class AppleUrlCategoriser(
    IAppleEpisodeResolver appleEpisodeResolver,
    IApplePodcastResolver applePodcastResolver,
    ILogger<AppleUrlCategoriser> logger)
    : IAppleUrlCategoriser
{
    public async Task<ResolvedAppleItem?> Resolve(
        PodcastServiceSearchCriteria criteria,
        Podcast? matchingPodcast,
        IndexingContext indexingContext)
    {
        var publisher = matchingPodcast != null && !string.IsNullOrWhiteSpace(matchingPodcast.PublisherName)
            ? matchingPodcast.PublisherName
            : criteria.Publisher ?? string.Empty;
        var findApplePodcastRequest = new FindApplePodcastRequest(
            matchingPodcast?.AppleId,
            matchingPodcast?.Name ?? criteria.ShowName,
            publisher
        );
        var podcast =
            await applePodcastResolver.FindPodcast(findApplePodcastRequest);

        if (podcast == null &&
            matchingPodcast != null &&
            !string.IsNullOrWhiteSpace(criteria.ShowName) &&
            !string.Equals(findApplePodcastRequest.PodcastName.Trim(), criteria.ShowName.Trim(),
                StringComparison.OrdinalIgnoreCase))
        {
            // #1980: the stored podcast name (often a YouTube channel title) found no Apple show; retry once with
            // the source show name (Spotify) and the source publisher. The stored AppleId route had its turn first.
            logger.LogInformation(
                "Apple show lookup retry: stored podcast name '{StoredName}' found no Apple show, retrying with source show name '{CriteriaShowName}'.",
                findApplePodcastRequest.PodcastName, criteria.ShowName);
            podcast = await applePodcastResolver.FindPodcast(new FindApplePodcastRequest(
                null,
                criteria.ShowName,
                criteria.Publisher ?? string.Empty));
        }

        if (podcast == null)
        {
            logger.LogWarning("Could not find podcast with name '{CriteriaShowName}'.", criteria.ShowName);
            return null;
        }

        if (matchingPodcast is {AppleId: null})
        {
            matchingPodcast.AppleId = podcast.Id;
        }

        var result = await FindEpisode(matchingPodcast, podcast, criteria, indexingContext);
        if (result == null && !string.IsNullOrWhiteSpace(criteria.SpotifyTitle))
        {
            var altCriteria = criteria with { EpisodeTitle = criteria.SpotifyTitle };
            result = await FindEpisode(matchingPodcast, podcast, altCriteria, indexingContext);
        }
        if (result != null)
        {
            return result;
        }
        if (!string.IsNullOrWhiteSpace(criteria.SpotifyTitle))
        {
            logger.LogWarning(
                "Could not find item with episode-title '{CriteriaEpisodeTitle}' or spotify-title '{CriteriaSpotifyTitle}' and for podcast with name '{CriteriaShowName}'.", criteria.EpisodeTitle, criteria.SpotifyTitle, criteria.ShowName);
        }
        else
        {
            logger.LogWarning(
                "Could not find item with episode-title '{CriteriaEpisodeTitle}' and for podcast with name '{CriteriaShowName}'.", criteria.EpisodeTitle, criteria.ShowName);
        }
        return null;
    }
    
    private async Task<ResolvedAppleItem?> FindEpisode(
        Podcast? matchingPodcast, 
        iTunesSearch.Library.Models.Podcast podcast,
        PodcastServiceSearchCriteria criteria,
        IndexingContext indexingContext)
    {
        var findEpisodeRequest = FindAppleEpisodeRequestFactory.Create(matchingPodcast, podcast, criteria);

        var ticks = EpisodeReleaseTolerance.GetToleranceTicks(
            matchingPodcast,
            criteria.Duration,
            findEpisodeRequest.YouTubePublishingDelay,
            findEpisodeRequest.ReleaseAuthority);

        var episode = await appleEpisodeResolver.FindEpisode(findEpisodeRequest, indexingContext,
                y => findEpisodeRequest.Released.HasValue &&
                     EpisodeReleaseTolerance.SpotifyCatalogueReleaseMatches(
                         y.Release,
                         findEpisodeRequest.Released.Value,
                         ticks,
                         matchingPodcast));

        if (episode != null)
        {
            return new ResolvedAppleItem(
                podcast.Id,
                episode.Id,
                podcast.Name,
                podcast.Description,
                podcast.ArtistName,
                episode.Title,
                episode.Description,
                episode.Release,
                episode.Duration,
                episode.Url.CleanAppleUrl(),
                episode.Explicit,
                episode.Image);
        }
        return null;
    }

    public async Task<ResolvedAppleItem> Resolve(Podcast? podcast,IEnumerable<Episode> episodes, Uri url, IndexingContext indexingContext)
    {
        if (podcast != null && episodes.Any(x =>
                EpisodeServicePresence.TryGetUrl(x, ServiceKeys.Apple) == url))
        {
            return new ResolvedAppleItem(new RedditPodcastPoster.Models.Episodes.PodcastEpisode(
                podcast,
                episodes.Single(x => EpisodeServicePresence.TryGetUrl(x, ServiceKeys.Apple) == url)));
        }

        var podcastId = AppleIdResolver.GetPodcastId(url);
        var episodeId = AppleIdResolver.GetEpisodeId(url);

        if (episodeId == null)
        {
            throw new InvalidOperationException($"Unable to find apple-episode-id in url '{url}'.");
        }

        if (podcastId == null)
        {
            throw new InvalidOperationException($"Unable to find apple-podcast-id in url '{url}'.");
        }

        var findAppleEpisodeRequest = FindAppleEpisodeRequestFactory.Create(podcastId.Value, episodeId.Value);

        var episode = await appleEpisodeResolver.FindEpisode(findAppleEpisodeRequest, indexingContext);

        var foundPodcast =
            await applePodcastResolver.FindPodcast(new FindApplePodcastRequest(podcastId, string.Empty, string.Empty));

        if (episode != null && foundPodcast != null)
        {
            return new ResolvedAppleItem(
                podcastId,
                episode.Id,
                foundPodcast.Name,
                foundPodcast.Description,
                foundPodcast.ArtistName,
                episode.Title,
                episode.Description,
                episode.Release,
                episode.Duration,
                episode.Url.CleanAppleUrl(),
                episode.Explicit,
                episode.Image);
        }

        throw new InvalidOperationException(
            $"Could not find item with apple-episode-id '{episodeId}' and apple-podcast-id '{podcastId}'.");
    }
}
