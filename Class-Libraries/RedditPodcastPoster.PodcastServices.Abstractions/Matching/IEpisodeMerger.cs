using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;

namespace RedditPodcastPoster.PodcastServices.Abstractions.Matching;

public interface IEpisodeMerger
{
    EpisodeMergeResult MergeEpisodes(
        PodcastBase podcast,
        IEnumerable<Episode> existingEpisodes,
        IEnumerable<Episode> episodesToMerge);

    /// <summary>
    /// As the three-argument merge, but the episodes in <paramref name="notToJoinLate"/> are never joined on
    /// late-publication clues (#2298).
    /// </summary>
    EpisodeMergeResult MergeEpisodes(
        PodcastBase podcast,
        IEnumerable<Episode> existingEpisodes,
        IEnumerable<Episode> episodesToMerge,
        IReadOnlyCollection<Episode> notToJoinLate);

    /// <summary>
    /// The incoming episodes that have a late-publication clue on a stored one (#2298), so a caller can check who else
    /// holds them before the merge. Changes nothing.
    /// </summary>
    IReadOnlyList<Episode> FindLatePublicationSuspects(
        PodcastBase podcast,
        IEnumerable<Episode> existingEpisodes,
        IEnumerable<Episode> episodesToMerge);

    /// <summary>
    /// The stored episode <see cref="MergeEpisodes"/> would merge <paramref name="incoming"/> into, changing nothing.
    /// </summary>
    EpisodeMatchLookup FindMatch(PodcastBase podcast, Episode incoming, IReadOnlyList<Episode> existingEpisodes);
}

/// <param name="Match">The episode that would be merged into; null when the incoming one is new or ambiguous.</param>
/// <param name="Ambiguous">Several stored episodes match and none is a clear winner.</param>
public sealed record EpisodeMatchLookup(Episode? Match, bool Ambiguous);
