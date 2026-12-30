using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.PodcastServices.Abstractions.Streaming;

namespace RedditPodcastPoster.StreamingCatalog;

/// <summary>
/// Link-only: host match, full URL in search, no scraper plugin project.
/// </summary>
public static class KanopyStreamingService
{
    public static readonly IStreamingServiceRegistration Registration =
        new StreamingServiceRegistration(StreamingService.Kanopy);
}
