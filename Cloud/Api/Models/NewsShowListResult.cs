using RedditPodcastPoster.Models.News;

namespace Api.Models;

public enum NewsShowListStatus
{
    Found,
    OrganisationNotFound,
    Failed
}

public record NewsShowListResult(
    NewsShowListStatus Status,
    IReadOnlyList<NewsShow>? Shows = null);
