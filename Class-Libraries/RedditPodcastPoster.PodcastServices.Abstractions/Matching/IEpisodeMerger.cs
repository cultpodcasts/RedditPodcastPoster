using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;

namespace RedditPodcastPoster.PodcastServices.Abstractions.Matching;

public interface IEpisodeMerger
{
    EpisodeMergeResult MergeEpisodes(
        Podcast podcast,
        IEnumerable<Episode> existingEpisodes,
        IEnumerable<Episode> episodesToMerge);

    /// <summary>
    /// The stored episode <see cref="MergeEpisodes"/> would merge <paramref name="incoming"/> into, changing nothing.
    /// </summary>
    EpisodeMatchLookup FindMatch(Podcast podcast, Episode incoming, IReadOnlyList<Episode> existingEpisodes);
}

/// <param name="Match">The episode that would be merged into; null when the incoming one is new or ambiguous.</param>
/// <param name="Ambiguous">Several stored episodes match and none is a clear winner.</param>
public sealed record EpisodeMatchLookup(Episode? Match, bool Ambiguous);
