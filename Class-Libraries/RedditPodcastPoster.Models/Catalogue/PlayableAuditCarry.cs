namespace RedditPodcastPoster.Models.Catalogue;

/// <summary>What a route that moves a playable into a new document takes with it (#1937; `docs/playable-audit-log.md`).</summary>
/// <param name="Log">The source document's audit log.</param>
/// <param name="FromParentId">The parent it moved from; null for a film.</param>
public sealed record AuditCarry(IReadOnlyList<AuditRecord>? Log, Guid? FromParentId);

/// <summary>
/// The history counterpart of <see cref="PostStateCarry"/>: a route that moves a playable into a new document calls
/// this next to it, before the save, so the history is not lost with the source row.
/// </summary>
public static class PlayableAuditCarry
{
    /// <summary>
    /// Hands <paramref name="from"/>'s log to <paramref name="into"/>. The repository uses it only when no document
    /// exists where <paramref name="into"/> is saved. Both may be the same object, in which case call this before
    /// its parent is changed.
    /// </summary>
    public static void Carry(IPlayable from, IPlayable into) =>
        into.SetMovedFrom(new AuditCarry(from.AuditLog?.ToList(), ParentId(from)));

    public static Guid? ParentId(IPlayable playable) => playable switch
    {
        Episodes.Episode episode => episode.PodcastId,
        News.NewsReport report => report.NewsOrganisationId,
        TvShows.TvShowEpisode episode => episode.TvShowId,
        _ => null
    };
}
