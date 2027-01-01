using RedditPodcastPoster.Episodes;
using RedditPodcastPoster.Episodes.Matching;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.Apple.Models;

namespace RedditPodcastPoster.PodcastServices.Apple.Factories;

public static class FindAppleEpisodeRequestFactory
{
    public static FindAppleEpisodeRequest Create(PodcastBase podcast, Episode episode) =>
        Create(podcast, episode, knownMisses: null);

    public static FindAppleEpisodeRequest Create(
        PodcastBase podcast,
        Episode episode,
        IReadOnlyList<EpisodeLookupMiss>? knownMisses)
    {
        var release = EpisodeReleaseTolerance.GetAudioReleaseForPlatformLookup(podcast, episode);
        var enrichingYouTubeDiscoveredEpisode =
            !string.IsNullOrWhiteSpace(EpisodeServicePresence.YouTubeEpisodeId(episode)) ||
            EpisodeServicePresence.HasUrl(episode, ServiceKeys.YouTube);
        return new FindAppleEpisodeRequest(
            podcast.AppleId,
            podcast.Name,
            EpisodeServicePresence.AppleEpisodeId(episode),
            episode.Title,
            release,
            podcast.ReleaseAuthority,
            episode.Length,
            podcast.YouTubePublishingDelay(),
            enrichingYouTubeDiscoveredEpisode,
            episode.Description,
            podcast.DefaultSubject,
            podcast.IgnoredSubjects,
            EpisodeLanguageResolution.ForEpisode(episode),
            podcast.AppleEpisodeCount,
            enrichingYouTubeDiscoveredEpisode ? episode.ReleaseUtc : null,
            podcast.DescriptionRegex,
            podcast.Id,
            episode.Id,
            knownMisses,
            podcast.EpisodeMatchRegex);
    }

    public static FindAppleEpisodeRequest Create(
        PodcastBase? podcast,
        iTunesSearch.Library.Models.Podcast applePodcast,
        PodcastServiceSearchCriteria criteria)
    {
        var criteriaFromYouTube = criteria.SourceAuthority == Service.YouTube;
        var release = criteria.Release;
        if (podcast != null)
        {
            release = EpisodeReleaseTolerance.GetAudioReleaseForPlatformLookup(
                podcast,
                criteria.Release,
                criteriaFromYouTube);
        }

        return new FindAppleEpisodeRequest(
            podcast?.AppleId ?? applePodcast.Id,
            applePodcast.Name,
            null,
            criteria.EpisodeTitle,
            release,
            podcast?.ReleaseAuthority,
            criteria.Duration,
            podcast?.YouTubePublishingDelay() ?? null,
            criteriaFromYouTube,
            criteria.EpisodeDescription,
            podcast?.DefaultSubject,
            podcast?.IgnoredSubjects,
            podcast?.Language,
            podcast?.AppleEpisodeCount ?? (applePodcast.EpisodeCount > 0 ? applePodcast.EpisodeCount : null),
            criteriaFromYouTube ? criteria.Release : null,
            podcast?.DescriptionRegex,
            EpisodeMatchRegex: podcast?.EpisodeMatchRegex);
    }

    public static FindAppleEpisodeRequest Create(long podcastId, long episodeId)
    {
        return new FindAppleEpisodeRequest(
            podcastId,
            string.Empty,
            episodeId,
            string.Empty,
            null,
            null,
            null,
            null);
    }
}
