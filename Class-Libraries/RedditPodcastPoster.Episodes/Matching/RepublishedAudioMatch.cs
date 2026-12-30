using System.Text.RegularExpressions;
using RedditPodcastPoster.Text.Matchers;

namespace RedditPodcastPoster.Episodes.Matching;

/// <summary>
/// #1888: an audio item (Spotify or Apple) published long after a stored YouTube-only episode of the same recording
/// (Scott Carney Investigates: the video <c>48. The Brainwashing Cult of Joe Dispenza</c>, 0:25:33, and the Spotify
/// episode <c>The brainwashing cult of Joe Dispenza</c>, 0:25:06, years later). No release window can hold, and the
/// titles differ by a leading ordinal and case, so the usual title rules miss. This is the one definition of the
/// evidence that stands in for the release: the title stems are exactly equal (case-insensitive; podcast name,
/// <c>Episode N</c> marker and leading <c>N.</c> ordinal removed; punctuation collapsed) and long enough to identify an
/// episode (<see cref="MinStemWords"/> words), no part, episode or ordinal number differs, and both durations are
/// known and within <see cref="DurationTolerance"/> (the tight cross-platform band, not the wide title-supported one).
/// <para>
/// It is the reverse direction of <see cref="LateYouTubeUploadMatch"/> and is used by URL submit
/// (<c>EpisodeHelper.IsMatchingEpisode</c>: submit, discovery accept, staged commit) and, since #1889, by the indexer
/// matcher (<see cref="EpisodePlatformMatcher"/>: audio released more than <see cref="MinReleaseGap"/> after the video, as a heuristic match the merge
/// scorer guards). A recycled title of fewer than <see cref="MinStemWords"/> words still does not match. Callers
/// decide that the stored side holds YouTube and the incoming side supplies the audio platform it lacks.
/// </para>
/// </summary>
public static partial class RepublishedAudioMatch
{
    /// <summary>
    /// Indexer only (Jon, 25 Dec 2026): audio counts as republished when released more than this after the video, so a
    /// week whose video has not arrived does not attach to an earlier one. URL submit does not apply it.
    /// </summary>
    public static readonly TimeSpan MinReleaseGap = TimeSpan.FromDays(30);

    public const int MinStemWords = 3;

    public static readonly TimeSpan DurationToleranceFloor = TimeSpan.FromMinutes(2);

    public const double DurationToleranceFraction = 0.03;

    /// <summary>
    /// #2298: how far apart a late video and its audio may be. Much tighter than <see cref="DurationTolerance"/>,
    /// because a new video under a recurring title must not attach to an old episode.
    /// </summary>
    public static readonly TimeSpan LateVideoDurationTolerance = TimeSpan.FromSeconds(5);

    /// <summary>
    /// <see cref="IsSameEpisode"/> with the durations also within <see cref="LateVideoDurationTolerance"/>.
    /// </summary>
    public static bool IsSameRecordingLateVideo(
        string youTubeTitle,
        TimeSpan youTubeLength,
        string audioTitle,
        TimeSpan audioLength,
        string? podcastName) =>
        (youTubeLength - audioLength).Duration() <= LateVideoDurationTolerance &&
        IsSameEpisode(youTubeTitle, youTubeLength, audioTitle, audioLength, podcastName);

    /// <summary>Greater of 2 minutes and 3% of the longer length.</summary>
    public static TimeSpan DurationTolerance(TimeSpan left, TimeSpan right)
    {
        var longer = left > right ? left : right;
        var proportional = TimeSpan.FromTicks((long)(longer.Ticks * DurationToleranceFraction));
        return proportional > DurationToleranceFloor ? proportional : DurationToleranceFloor;
    }

    public static bool IsSameEpisode(
        string youTubeTitle,
        TimeSpan youTubeLength,
        string audioTitle,
        TimeSpan audioLength,
        string? podcastName)
    {
        if (youTubeLength <= TimeSpan.Zero || audioLength <= TimeSpan.Zero ||
            (youTubeLength - audioLength).Duration() > DurationTolerance(youTubeLength, audioLength))
        {
            return false;
        }

        if (EpisodeTitlePartMarkers.Conflict(youTubeTitle, audioTitle) ||
            OrdinalsDiffer(youTubeTitle, audioTitle))
        {
            return false;
        }

        var youTubeStem = Stem(youTubeTitle, podcastName);
        var audioStem = Stem(audioTitle, podcastName);
        return CountWords(youTubeStem) >= MinStemWords &&
               string.Equals(youTubeStem, audioStem, StringComparison.Ordinal);
    }

    /// <summary>
    /// <see cref="LateYouTubeUploadMatch.Stem"/> with a leading <c>N.</c> / <c>N:</c> / <c>N -</c> / <c>#N -</c> ordinal
    /// removed first. A bare leading number with no separator (<c>7 Habits</c>, <c>2024 Predictions</c>) is kept.
    /// </summary>
    public static string Stem(string title, string? podcastName) =>
        LateYouTubeUploadMatch.Stem(LeadingOrdinal().Replace(title, string.Empty, 1), podcastName);

    private static bool OrdinalsDiffer(string left, string right)
    {
        var leftNumbers = Numbers(left);
        var rightNumbers = Numbers(right);
        return leftNumbers.Count > 0 && rightNumbers.Count > 0 && !leftNumbers.SetEquals(rightNumbers);
    }

    private static HashSet<int> Numbers(string title)
    {
        var numbers = new HashSet<int>(EpisodeTitlePartMarkers.Episodes(title));
        var match = LeadingOrdinal().Match(title);
        if (match.Success && int.TryParse(match.Groups["n"].Value, out var ordinal))
        {
            numbers.Add(ordinal);
        }

        return numbers;
    }

    private static int CountWords(string stem) =>
        stem.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;

    [GeneratedRegex(@"^\s*#?(?<n>\d{1,4})\s*[.:)\-–—]\s+", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingOrdinal();
}
