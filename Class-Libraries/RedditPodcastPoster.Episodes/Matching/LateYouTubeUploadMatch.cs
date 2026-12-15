using System.Text.RegularExpressions;
using RedditPodcastPoster.Text.Matchers;

namespace RedditPodcastPoster.Episodes.Matching;

/// <summary>
/// #1806: a YouTube video uploaded long after the audio episode (82 days for The Cult on the Cape episode 44) can
/// never satisfy the release windows, which look at days. This is the one definition of the evidence that stands in
/// for them: both titles carry the same <c>Episode N</c> marker (no part conflict), the titles have the same stem
/// once the podcast name and the marker are removed (equal, or fuzzy at <see cref="MinStemScore"/>), and the
/// durations are inside <see cref="EpisodeDurationTolerance.TitleSupportedYouTubeAudio"/>.
/// <para>
/// It is shared by the indexer matcher (<see cref="EpisodePlatformMatcher"/>, where it yields
/// <see cref="EpisodeMatchKind.Heuristic"/> so the merge scorer still guards it) and by URL submit
/// (<c>EpisodeHelper.IsMatchingEpisode</c>). Callers decide which side is the YouTube video and that the audio side
/// lacks YouTube; this class only compares the two titles and lengths.
/// </para>
/// </summary>
public static partial class LateYouTubeUploadMatch
{
    /// <summary>Same bar as the cross-platform title credit (<see cref="CrossPlatformMatchScorer"/>).</summary>
    public const int MinStemScore = 70;

    public static bool IsSameEpisode(
        string audioTitle,
        TimeSpan audioLength,
        string youTubeTitle,
        TimeSpan youTubeLength,
        string? podcastName)
    {
        if (!EpisodeTitlePartMarkers.SameEpisodeNumber(audioTitle, youTubeTitle))
        {
            return false;
        }

        if (audioLength <= TimeSpan.Zero || youTubeLength <= TimeSpan.Zero)
        {
            return false;
        }

        var band = EpisodeDurationTolerance.TitleSupportedYouTubeAudio(audioLength, youTubeLength);
        if ((audioLength - youTubeLength).Duration() >= band)
        {
            return false;
        }

        var audioStem = Stem(audioTitle, podcastName);
        var youTubeStem = Stem(youTubeTitle, podcastName);
        if (audioStem.Length == 0 || youTubeStem.Length == 0)
        {
            // "Episode 44" alone is not evidence: with no stem the number and a wide duration band would carry it.
            return false;
        }

        return string.Equals(audioStem, youTubeStem, StringComparison.Ordinal) ||
               FuzzyMatcher.Score(audioStem, youTubeStem) >= MinStemScore;
    }

    /// <summary>
    /// The title without the podcast name and the <c>Episode N</c> marker, lower-cased, with punctuation and
    /// separators collapsed to single spaces: <c>"The Cult on the Cape | Episode 44 - Stories from the Stand"</c>
    /// and <c>"Episode 44 Stories from the Stand"</c> both give <c>"stories from the stand"</c>.
    /// </summary>
    public static string Stem(string title, string? podcastName)
    {
        var stem = title;
        if (!string.IsNullOrWhiteSpace(podcastName))
        {
            stem = stem.Replace(podcastName.Trim(), " ", StringComparison.OrdinalIgnoreCase);
        }

        stem = EpisodeTitlePartMarkers.WithoutEpisodeMarkers(stem);
        stem = NonWordRun().Replace(stem, " ");
        return stem.Trim().ToLowerInvariant();
    }

    [GeneratedRegex(@"[^\p{L}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex NonWordRun();
}
