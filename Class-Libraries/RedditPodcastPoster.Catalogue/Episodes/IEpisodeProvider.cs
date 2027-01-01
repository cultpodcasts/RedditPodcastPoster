using RedditPodcastPoster.Models.Podcasts;
using Podcast = RedditPodcastPoster.Models.Podcasts.Podcast;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;

namespace RedditPodcastPoster.Catalogue.Episodes;

public interface IEpisodeProvider
{
    Task<IList<Episode>> GetEpisodes(
        PodcastBase podcast,
        IEnumerable<Episode> episodes,
        IndexingContext indexingContext);
}
