namespace RedditPodcastPoster.Episodes.Matching;

/// <summary>How <see cref="IEpisodePlatformMatcher.Classify"/> reached its decision.</summary>
public enum EpisodeMatchKind
{
    /// <summary>Not a match.</summary>
    None = 0,

    /// <summary>
    /// Same platform id, exact title with duration and release-strategy alignment
    /// (<c>EpisodesReleaseMatch</c>), or the podcast's EpisodeMatchRegex. Never scored.
    /// </summary>
    Certain = 1,

    /// <summary>
    /// Fuzzy title + duration + release-strategy alignment, or release + duration.
    /// Scored by the merge scorer when enabled.
    /// </summary>
    Heuristic = 2,

    /// <summary>
    /// Only <see cref="RepublishedAudioMatch"/> evidence (#1889), with no release alignment. Used when no stored episode
    /// matches by another rule, so it never makes a release-aligned match ambiguous; scored as a heuristic match.
    /// </summary>
    RepublishedAudio = 3
}
