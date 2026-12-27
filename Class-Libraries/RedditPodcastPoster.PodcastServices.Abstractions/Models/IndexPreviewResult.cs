using RedditPodcastPoster.Models.Episodes;

namespace RedditPodcastPoster.PodcastServices.Abstractions.Models;

/// <summary>
/// Read-only outcome of a dry-run index of one podcast: how many episodes an index would add to the catalogue.
/// Nothing is saved to produce it (cultpodcasts/RedditPodcastPoster#1433).
/// </summary>
/// <param name="NewEpisodeCount">
/// Episodes the index would add: found on YouTube, Spotify or Apple, not already stored, not catalogue-owned, not
/// dropped by the short-episode floor, and not removed by elimination terms.
/// </param>
/// <param name="IgnoredEpisodeCount">The subset of <paramref name="NewEpisodeCount"/> that would be saved as ignored.</param>
/// <param name="Episodes">
/// Every episode the pass would add (before ignore-all, index-removed, and elimination terms are applied) plus
/// cross-platform merge candidates (<c>MergedEpisodes.NewDetails</c>). The confirm indexes this set instead of
/// discovering again (#1656 / #1655). Null when a caller has no set to hand over.
/// </param>
public record IndexPreviewResult(
    int NewEpisodeCount,
    int IgnoredEpisodeCount,
    IReadOnlyList<Episode>? Episodes = null);
