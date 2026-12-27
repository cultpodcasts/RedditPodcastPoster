using RedditPodcastPoster.Models.TvShows;

namespace RedditPodcastPoster.Catalogue.TvShows;

/// <summary>
/// Read-only diff of a TV show's upstream episode list (TheTVDB) against its stored catalogue episodes (RPP #1673,
/// slice a). Never writes, stages or submits. See docs/tv-episode-list-diff.md.
/// </summary>
public interface ITvShowEpisodeListDiff
{
    Task<TvShowEpisodeListDiffReport> DiffAsync(
        TvShow tvShow,
        TvShowEpisodeListDiffOptions? options = null,
        CancellationToken cancellationToken = default);
}
