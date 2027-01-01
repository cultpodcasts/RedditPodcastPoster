using RedditPodcastPoster.Models.Podcasts;
using Episode = RedditPodcastPoster.Models.Episodes.Episode;

namespace Api.Models;

public enum PublicEpisodeGetStatus
{
    Ok,
    NotFound,
    Failed
}

public record PublicEpisodeGetResult(
    PublicEpisodeGetStatus Status,
    Episode? Episode = null,
    PodcastBase? Podcast = null,
    PlayableKind? Kind = null);
