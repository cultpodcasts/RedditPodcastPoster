using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.EpisodeLookup;

/// <summary>
/// Index-flow miss memory recorded during a DI scope (typically one Indexer activity). Platforms are never
/// cross-used. <see cref="Seed"/> loads the podcast's <see cref="EpisodeLookupMisses"/> rows for skip checks;
/// <see cref="PodcastUpdater"/> applies <see cref="TryGetChanges"/> onto that document (upsert/delete) — not
/// onto the podcast save (#1558).
/// </summary>
public interface ICatalogueLookupMisses
{
    /// <summary>
    /// Loads remembered misses for <paramref name="podcastId"/> so Index lookups can skip unchanged fingerprints.
    /// Call once at the start of an Index pass after reading the miss document (or with an empty list when absent).
    /// </summary>
    void Seed(Guid podcastId, IReadOnlyList<EpisodeLookupMiss>? knownMisses);

    /// <summary>Seeded known misses for <paramref name="podcastId"/> (empty when never seeded).</summary>
    IReadOnlyList<EpisodeLookupMiss> GetKnown(Guid podcastId);

    void RecordMiss(
        Guid podcastId,
        Guid episodeId,
        Service platform,
        string? newestCatalogueId,
        int? showTotal,
        DateTime lastFullAttemptUtc);

    void Clear(Guid podcastId, Guid episodeId, Service platform);

    /// <summary>
    /// Pending record/clear mutations for <paramref name="podcastId"/> this scope. False when none.
    /// </summary>
    bool TryGetChanges(Guid podcastId, out IReadOnlyList<CatalogueLookupMissChange> changes);
}

/// <summary>One pending mutation for a podcast's <see cref="EpisodeLookupMisses"/> miss list.</summary>
public sealed record CatalogueLookupMissChange(
    Guid EpisodeId,
    Service Platform,
    bool Clear,
    string? NewestCatalogueId = null,
    int? ShowTotal = null,
    DateTime? LastFullAttemptUtc = null);

/// <inheritdoc />
public sealed class CatalogueLookupMisses : ICatalogueLookupMisses
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<
        (Guid PodcastId, Guid EpisodeId, Service Platform), CatalogueLookupMissChange> _changes = new();

    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, IReadOnlyList<EpisodeLookupMiss>>
        _known = new();

    public void Seed(Guid podcastId, IReadOnlyList<EpisodeLookupMiss>? knownMisses)
    {
        if (podcastId == Guid.Empty)
        {
            return;
        }

        _known[podcastId] = knownMisses is { Count: > 0 }
            ? knownMisses.ToList()
            : Array.Empty<EpisodeLookupMiss>();
    }

    public IReadOnlyList<EpisodeLookupMiss> GetKnown(Guid podcastId) =>
        _known.TryGetValue(podcastId, out var known) ? known : Array.Empty<EpisodeLookupMiss>();

    public void RecordMiss(
        Guid podcastId,
        Guid episodeId,
        Service platform,
        string? newestCatalogueId,
        int? showTotal,
        DateTime lastFullAttemptUtc)
    {
        if (podcastId == Guid.Empty || episodeId == Guid.Empty || !IsCatalogueService(platform))
        {
            return;
        }

        _changes[(podcastId, episodeId, platform)] = new CatalogueLookupMissChange(
            episodeId, platform, Clear: false, newestCatalogueId, showTotal, lastFullAttemptUtc);
    }

    public void Clear(Guid podcastId, Guid episodeId, Service platform)
    {
        if (podcastId == Guid.Empty || episodeId == Guid.Empty || !IsCatalogueService(platform))
        {
            return;
        }

        _changes[(podcastId, episodeId, platform)] = new CatalogueLookupMissChange(
            episodeId, platform, Clear: true);
    }

    public bool TryGetChanges(Guid podcastId, out IReadOnlyList<CatalogueLookupMissChange> changes)
    {
        var list = _changes
            .Where(x => x.Key.PodcastId == podcastId)
            .Select(x => x.Value)
            .ToList();
        changes = list;
        return list.Count > 0;
    }

    private static bool IsCatalogueService(Service platform) =>
        platform is Service.Spotify or Service.Apple or Service.YouTube;
}
