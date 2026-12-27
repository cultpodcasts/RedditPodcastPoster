using RedditPodcastPoster.Models.Serialization;

namespace RedditPodcastPoster.Models.Catalogue;

/// <summary>
/// #1929: the create-time stamp of a catalogue playable (podcast episode, TV episode, news report, film).
/// <see cref="Stamp"/> is called once on every path that creates a new row and nowhere else, so an update,
/// enrichment, merge or attach never rewrites it; a move copies the source's value (<c>CatalogueParentKindMapper</c>).
/// Rows created before this member existed have null and are never posted on an Apple URL.
/// </summary>
public static class CatalogueCreated
{
    /// <summary>Stamps <paramref name="playable"/> with <paramref name="nowUtc"/> (UTC) unless it already has a stamp.</summary>
    public static T Stamp<T>(T playable, DateTime nowUtc) where T : class, IPlayable
    {
        ArgumentNullException.ThrowIfNull(playable);
        playable.Created ??= UtcDateTimes.ToUtc(nowUtc);
        return playable;
    }

    /// <summary>Stamps with the current UTC time.</summary>
    public static T Stamp<T>(T playable) where T : class, IPlayable => Stamp(playable, DateTime.UtcNow);
}
