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

    /// <summary>
    /// Atomically claims the automatic post due at <paramref name="utcNow"/>, spacing automatic posts over the day
    /// (#2268, <see cref="Models.Social.XPostSpacing"/>). Returns null when claimed. Otherwise claims nothing and returns
    /// the earliest time to try again (<paramref name="utcNow"/> itself when contention could not be resolved). It does
    /// not count a post: <see cref="TryReserveAsync"/> still does. With no posts a day there is nothing to space.
    /// </summary>
    Task<DateTime?> ClaimAutomaticPostAsync(DateTime utcNow, int postsPerDay,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gives back the claim made at <paramref name="claimedUtc"/> for a post that did not go out. Does nothing when a
    /// later claim has replaced it.
    /// </summary>
    Task ReleaseAutomaticPostAsync(DateTime claimedUtc, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records that a post made by hand went out at <paramref name="utcNow"/>, so that the next automatic post is spaced
    /// from it (#2321). It does not count a post: <see cref="TryReserveAsync"/> does. An earlier time than the stored one
    /// changes nothing. Throws when contention could not be resolved.
    /// </summary>
    Task RecordManualPostAsync(DateTime utcNow, CancellationToken cancellationToken = default);
}
