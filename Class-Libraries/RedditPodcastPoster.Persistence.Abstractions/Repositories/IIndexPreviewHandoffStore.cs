using RedditPodcastPoster.Models.Episodes;

namespace RedditPodcastPoster.Persistence.Abstractions.Repositories;

/// <summary>
/// Per-podcast hand-off of the episodes a backlog-index preview found to the confirm that follows it
/// (cultpodcasts/RedditPodcastPoster#1656 / #1655). One hand-off per podcast; a newer preview replaces it. It expires on
/// its own (<see cref="RedditPodcastPoster.Models.Catalogue.IndexPreviewHandoff.LifetimeSeconds"/>).
/// </summary>
public interface IIndexPreviewHandoffStore
{
    /// <summary>
    /// Keeps <paramref name="episodes"/> as the hand-off of <paramref name="podcastId"/>, replacing any earlier one.
    /// Returns when it expires.
    /// </summary>
    Task<DateTime> Save(
        Guid podcastId,
        IReadOnlyList<Episode> episodes,
        int newEpisodeCount,
        int ignoredEpisodeCount,
        DateTime nowUtc,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The live hand-off of <paramref name="podcastId"/>, or null when none exists, it has expired at
    /// <paramref name="nowUtc"/>, or it is incomplete (a missing or mismatched chunk).
    /// </summary>
    Task<IndexPreviewHandoffSnapshot?> TryGet(
        Guid podcastId,
        DateTime nowUtc,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// One point read of the hand-off header of <paramref name="podcastId"/>: whether a live (unexpired) hand-off exists,
    /// which attempt it is and how many episodes it holds, without reading its chunks. Null when none is live. The
    /// confirm uses it to answer <c>409 previewExpired</c> synchronously and to key a job to the attempt it works through.
    /// </summary>
    Task<IndexPreviewHandoffHeader?> Peek(
        Guid podcastId,
        DateTime nowUtc,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lets a backlog-confirm job (#1668) keep working through the hand-off of <paramref name="podcastId"/> after the
    /// 10-minute preview lifetime: extends the expiry of the hand-off (header and chunks) of
    /// <paramref name="expectedAttemptId"/> to <paramref name="nowUtc"/> plus <paramref name="lifetime"/>. Never shortens it.
    /// Returns the new expiry, or null when no live hand-off of that attempt exists (missing, expired or superseded).
    /// </summary>
    Task<DateTime?> Retain(
        Guid podcastId,
        Guid expectedAttemptId,
        DateTime nowUtc,
        TimeSpan lifetime,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes the hand-off of <paramref name="podcastId"/> only when it still belongs to
    /// <paramref name="expectedAttemptId"/>. A missing or superseded hand-off is not an error.
    /// </summary>
    Task Delete(Guid podcastId, Guid expectedAttemptId, CancellationToken cancellationToken = default);
}

/// <summary>A live hand-off: the episodes the preview found and when it was taken and expires.</summary>
public sealed record IndexPreviewHandoffSnapshot(
    Guid PodcastId,
    Guid AttemptId,
    DateTime CreatedUtc,
    DateTime ExpiresUtc,
    int NewEpisodeCount,
    int IgnoredEpisodeCount,
    IReadOnlyList<Episode> Episodes,
    string? ETag = null);

/// <summary>The header of a live hand-off: what <see cref="IIndexPreviewHandoffStore.Peek"/> returns (no episodes).</summary>
public sealed record IndexPreviewHandoffHeader(
    Guid PodcastId,
    Guid AttemptId,
    DateTime CreatedUtc,
    DateTime ExpiresUtc,
    int NewEpisodeCount,
    int IgnoredEpisodeCount,
    int EpisodeCount);
