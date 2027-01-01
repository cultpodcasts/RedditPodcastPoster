using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.YouTube.Models;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using EpisodeModel = RedditPodcastPoster.Models.Episodes.Episode;

namespace RedditPodcastPoster.PodcastServices.YouTube.Services;

public interface IYouTubeUrlCategoriser
{
    Task<ResolvedYouTubeItem?> Resolve(PodcastBase? podcasts, 
        IList<EpisodeModel> podcastEpisodes,
        Uri url, 
        IndexingContext indexingContext);

    Task<ResolvedYouTubeItem?> Resolve(PodcastServiceSearchCriteria criteria, 
        PodcastBase? matchingPodcast,
        IList<EpisodeModel> episodes,
        IndexingContext indexingContext);
}
