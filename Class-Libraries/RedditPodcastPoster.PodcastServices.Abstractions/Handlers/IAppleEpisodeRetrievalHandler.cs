using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;

namespace RedditPodcastPoster.PodcastServices.Abstractions.Handlers;

public interface IAppleEpisodeRetrievalHandler 
{
    Task<EpisodeRetrievalHandlerResponse> GetEpisodes(PodcastBase podcast, IndexingContext indexingContext);
}
