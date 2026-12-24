namespace RedditPodcastPoster.Persistence.Abstractions.Repositories;

/// <summary>
/// The persisted per-UTC-day count of X URL posts behind the daily spend guard (#1203). The count is reserved
/// before a post is sent and released when the post did not go out, so a failed post never consumes budget and two
/// concurrent runs cannot both take the last slot.
/// </summary>
public interface IXDailyPostSpendStore
{
    /// <summary>
    /// Atomically takes one slot for <paramref name="utcDay"/>. Returns false, taking nothing, when the day already
    /// holds <paramref name="cap"/> posts, or when contention could not be resolved (fails closed).
    /// A stored count for an earlier day is treated as zero.
    /// </summary>
    Task<bool> TryReserveAsync(DateOnly utcDay, int cap, CancellationToken cancellationToken = default);

    /// <summary>
    /// The posts counted for <paramref name="utcDay"/>, changing nothing. 0 when nothing is stored or the stored day is
    /// earlier; <see cref="int.MaxValue"/> when the stored day is later (a reservation would be refused).
    /// </summary>
    Task<int> GetPostsAsync(DateOnly utcDay, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gives back a slot taken by <see cref="TryReserveAsync"/> for a post that did not go out. Does nothing when
    /// the stored day is not <paramref name="utcDay"/> or the count is already zero.
    /// </summary>
    Task ReleaseAsync(DateOnly utcDay, CancellationToken cancellationToken = default);
}
