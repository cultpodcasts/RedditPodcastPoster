using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.PodcastServices.Abstractions.Models;

public record EnrichmentResult(
    PodcastBase Podcast,
    Episode Episode,
    EnrichmentContext EnrichmentContext);
