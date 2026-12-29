using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.Catalogue.Podcasts;

public interface IPodcastFactory
{
    Task<Podcast> Create(string podcastName);

    /// <summary>A podcast that is only shown, never saved: no file key is chosen or claimed.</summary>
    Podcast Draft(string podcastName);
}
