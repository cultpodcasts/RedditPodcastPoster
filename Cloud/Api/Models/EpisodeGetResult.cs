using RedditPodcastPoster.Models.Podcasts;
using Episode = RedditPodcastPoster.Models.Episodes.Episode;
using Subject = RedditPodcastPoster.Models.Subjects.Subject;

namespace Api.Models;

public enum EpisodeGetStatus
{
    Ok,
    EpisodeNotFound,
    PodcastNotFound,
    Failed
}

public record EpisodeGetResult(
    EpisodeGetStatus Status,
    Episode? Episode = null,
    PodcastBase? Podcast = null,
    IReadOnlyList<Subject>? Subjects = null,
    PlayableKind? Kind = null);
