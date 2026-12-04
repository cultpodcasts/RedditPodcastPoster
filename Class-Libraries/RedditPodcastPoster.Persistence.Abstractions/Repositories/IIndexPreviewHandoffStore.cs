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
