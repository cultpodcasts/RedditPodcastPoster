using System.Linq.Expressions;
using RedditPodcastPoster.Models.Episodes;

namespace RedditPodcastPoster.Persistence.Abstractions.Repositories;

/// <summary>
/// Podcast episodes only. A <see cref="PodcastEpisode"/> with <see cref="PodcastEpisode.IsCataloguePlayable"/> set
/// (a TV episode, news report or film projected for social posting) carries a projection <see cref="Episode"/>
/// that must never be saved here: it would write a fake episode into the Episodes container. Callers that take a
/// <see cref="PodcastEpisode"/> and save its episode must route catalogue playables to their own repository
/// (as <c>ICataloguePlayableSocialPosts</c> does) or reject them.
/// </summary>
public interface IEpisodeRepository : IRepository<Episode>, IFilterableRepository<Episode>
{
    Task<Episode?> GetEpisode(Guid podcastId, Guid episodeId);

    /// <summary>Point read that also returns the ETag; null when the episode does not exist.</summary>
    Task<ETagged<Episode>?> GetEpisodeWithETag(Guid podcastId, Guid episodeId);

    /// <summary>
    /// Replace the episode when its current ETag is <paramref name="etag"/>. False on a mismatch or a missing row.
    /// Does not update homepage counts or the podcast's latest-release (callers use this when those have not changed).
    /// </summary>
    Task<bool> TryReplace(Episode episode, string etag);
    Task<int> Count(Guid podcastId);
    IAsyncEnumerable<Episode> GetByPodcastId(Guid podcastId);
    IAsyncEnumerable<Episode> GetByPodcastId(Guid podcastId, Expression<Func<Episode, bool>> selector);

    /// <summary>
    /// Projected read of one podcast's episodes, with the Cosmos partition pinned to <paramref name="podcastId"/>.
    /// <typeparamref name="TProjection"/> must be a parameterless type with settable members built in a member-init
    /// <paramref name="projection"/> (a Cosmos requirement).
    /// </summary>
    IAsyncEnumerable<TProjection> GetByPodcastId<TProjection>(
        Guid podcastId,
        Expression<Func<Episode, bool>> selector,
        Expression<Func<Episode, TProjection>> projection);
    Task<Episode?> GetMostRecentByPodcastId(Guid podcastId);
    /// <summary>Podcast episodes only; never a catalogue projection (see the interface remarks).</summary>
    Task Save(IEnumerable<Episode> episodes);

    /// <summary>
    /// Saves an episode read from a backup. Where none is stored, the backup's audit log is kept (#1937); otherwise
    /// this is a save.
    /// </summary>
    Task Restore(Episode episode);
    Task Delete(Guid podcastId, Guid episodeId);

    /// <summary>
    /// Deletes the row only if it is still the version <paramref name="etag"/> was read from (#2209). False when the
    /// row has changed, so nothing was deleted; true when it is deleted or was already gone.
    /// </summary>
    Task<bool> TryDelete(Guid podcastId, Guid episodeId, string etag);

    /// <summary>
    /// Point-deletes <paramref name="episodes"/> from <paramref name="podcastId"/>'s partition with bounded
    /// parallelism (<see cref="CatalogueBulkWrite.Parallelism"/>), retrying throttling. Every episode must belong to
    /// <paramref name="podcastId"/>; this is checked before any delete, so a refused call deletes nothing. A missing
    /// row is skipped. Unlike <see cref="Delete"/> there are no side effects: no per-episode read, no home page
    /// counter change and no latest-release recompute. Callers that need those own them.
    /// </summary>
    Task<EpisodeBulkDeleteResult> DeleteMany(Guid podcastId, IReadOnlyCollection<Episode> episodes);

    /// <summary>
    /// Surgical Cosmos patch of <c>/guests</c> only. Does not touch handle fields or other properties.
    /// </summary>
    Task PatchGuests(Guid podcastId, Guid episodeId, string[] guests);
}