using Api.Models;
using Episode = RedditPodcastPoster.Models.Episodes.Episode;
using Podcast = RedditPodcastPoster.Models.Podcasts.Podcast;

namespace Api.Services.Episodes;

public interface IEpisodeUpdateService
{
    Task<EpisodeUpdateResult> UpdateAsync(
        EpisodeChangeRequestWrapper request,
        CancellationToken cancellationToken);

    /// <summary>
    /// As <see cref="UpdateAsync"/>, but only while the episode meets <paramref name="condition"/>, judged on the same
    /// read the write is conditional on. A change to another item's YouTube ids is not checked, so the request must
    /// name none. Throws when a write fails, as the outcome is then unknown.
    /// </summary>
    Task<EpisodeUpdateResult> UpdateIfAsync(
        Podcast podcast,
        Guid episodeId,
        EpisodeChangeRequest request,
        Func<Episode, bool> condition,
        CancellationToken cancellationToken);
}
