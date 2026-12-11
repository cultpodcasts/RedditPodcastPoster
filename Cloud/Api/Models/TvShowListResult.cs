using RedditPodcastPoster.Models.TvShows;

namespace Api.Models;

public enum TvShowListStatus
{
    Found,
    OrganisationNotFound,
    Failed
}

public record TvShowListResult(TvShowListStatus Status, IReadOnlyList<TvShow>? Shows = null);
