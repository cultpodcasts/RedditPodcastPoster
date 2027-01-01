using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.Episodes.Matching;

public sealed record ReleaseMatchContext(
    PodcastBase Podcast,
    Episode ExistingEpisode,
    Episode IncomingEpisode);
