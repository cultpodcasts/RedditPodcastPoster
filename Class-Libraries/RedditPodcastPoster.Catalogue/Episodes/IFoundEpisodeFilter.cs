using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.Catalogue.Episodes;

public interface IFoundEpisodeFilter
{
    IList<Episode> ReduceEpisodes(PodcastBase podcast, IList<Episode> episodes);
}
