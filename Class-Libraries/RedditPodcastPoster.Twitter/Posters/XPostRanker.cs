using RedditPodcastPoster.Models.Episodes;

namespace RedditPodcastPoster.Twitter.Posters;

/// <summary>
/// Orders the items that are already eligible for an X post (#1947 / #1989, docs/budgeted-x-posting.md section 3.3).
/// Pure: no I/O, no clock, no spend. Ranking decides order only; the daily spend guard in
/// <see cref="Tweeter"/> still decides whether a post may go out.
/// </summary>
public static class XPostRanker
{
    /// <summary>
    /// Rules, strictly in this order (D1):
    /// 1. an item whose episode id is in <paramref name="heroEpisodeIds"/> ranks above every non-hero;
    /// 2. among those, an item with a curator rank ranks above an un-ordered one, ascending by rank;
    /// 3. newest release first (the same fallback as today);
    /// 4. final tie-break (D8): earlier release, then episode id ascending, so two runs never disagree.
    /// A hero is ordered among heroes by rules 2 to 4. A hero id or curator-rank entry that matches no eligible
    /// item is ignored (a stale entry never makes an ineligible item eligible).
    /// </summary>
    public static IReadOnlyList<PodcastEpisode> Rank(
        IEnumerable<PodcastEpisode> eligible,
        IReadOnlySet<Guid> heroEpisodeIds,
        IReadOnlyDictionary<Guid, int> curatorRanks) =>
        eligible
            .OrderBy(x => heroEpisodeIds.Contains(x.Episode.Id) ? 0 : 1)
            .ThenBy(x => curatorRanks.TryGetValue(x.Episode.Id, out var rank) ? rank : int.MaxValue)
            .ThenByDescending(x => x.Episode.ReleaseUtc)
            .ThenBy(x => x.Episode.ReleaseUtc)
            .ThenBy(x => x.Episode.Id)
            .ToArray();
}
