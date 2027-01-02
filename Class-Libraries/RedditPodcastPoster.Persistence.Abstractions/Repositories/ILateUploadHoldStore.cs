using RedditPodcastPoster.Models.LateUploads;

namespace RedditPodcastPoster.Persistence.Abstractions.Repositories;

/// <summary>Held late uploads (dedicated <c>LateUploadHolds</c> container, #2308).</summary>
public interface ILateUploadHoldStore
{
    Task<LateUploadHold?> Get(Guid holdId, CancellationToken cancellationToken = default);

    /// <summary>Every hold that is not <see cref="LateUploadHoldState.Decided"/>, oldest first.</summary>
    Task<IReadOnlyList<LateUploadHold>> ListUndecided(CancellationToken cancellationToken = default);

    /// <summary>Upserts the hold, setting its <c>ttl</c> from its state and decision.</summary>
    Task Save(LateUploadHold hold, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the hold only if it has not changed since it was read (<see cref="LateUploadHold.ETag"/>), setting
    /// <c>ttl</c> as <see cref="Save"/> does. On success the new ETag is put on <paramref name="hold"/>; false when
    /// another write got there first.
    /// </summary>
    Task<bool> TryReplace(LateUploadHold hold, CancellationToken cancellationToken = default);

    Task<int> Count();

    IAsyncEnumerable<LateUploadHold> GetAll();
}
