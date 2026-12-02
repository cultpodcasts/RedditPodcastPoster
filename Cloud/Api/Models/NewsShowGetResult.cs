using RedditPodcastPoster.Models.News;

namespace Api.Models;

public enum NewsShowGetStatus
{
    Found,
    NotFound,
    Conflict,
    Failed
}

public record NewsShowGetResult(
    NewsShowGetStatus Status,
    NewsShow? NewsShow = null,
    IReadOnlyList<Guid>? AmbiguousIds = null);
