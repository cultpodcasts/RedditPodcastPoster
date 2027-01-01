using RedditPodcastPoster.Episodes.Extensions;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.Episodes.Matching;

/// <summary>
/// #2107 (Jon, 26 Dec 2026): a release window can be wide enough to reach last week's video. Audio does not attach
/// to a stored video-only episode when it is at least one usual release interval later than that video's audio was
/// expected. The interval comes from the show's stored episodes.
/// </summary>
public static class UsualReleaseInterval
{
    /// <summary>Fewer gaps than this between stored release dates say nothing about how often a show releases.</summary>
    public const int MinGaps = 3;

    /// <summary>Only the latest gaps count, so a show that changed how often it releases is judged by how it does now.</summary>
    public const int RecentGaps = 12;

    /// <summary>
    /// The median number of days between the latest distinct release dates of the stored episodes that are neither
    /// removed nor ignored; null when there are too few of them.
    /// </summary>
    public static int? Days(IEnumerable<Episode> storedEpisodes)
    {
        var days = storedEpisodes
            .Where(x => !x.Removed && !x.Ignored && x.ReleaseUtc != DateTime.MinValue)
            .Select(x => DateOnly.FromDateTime(x.ReleaseUtc).DayNumber)
            .Distinct()
            .OrderByDescending(x => x)
            .Take(RecentGaps + 1)
            .ToList();
        if (days.Count <= MinGaps)
        {
            return null;
        }

        var gaps = days.Zip(days.Skip(1), (later, earlier) => later - earlier).Order().ToList();
        return gaps[gaps.Count / 2];
    }

    /// <summary>
    /// The rule: <paramref name="stored"/> is video-only and <paramref name="incoming"/> audio is a later release's.
    /// False when the show has no usual interval. Used by the merger and by Spotify / Apple enrichment (#2141).
    /// </summary>
    public static bool IsLaterReleasesAudio(PodcastBase podcast, Episode stored, Episode incoming, int? intervalDays) =>
        intervalDays is { } days &&
        IsAudioForStoredVideoOnly(stored, incoming) &&
        IsAtLeastOneIntervalLater(podcast, stored, incoming, days);

    /// <summary>True when <paramref name="stored"/> has video and no audio, and <paramref name="incoming"/> is audio only.</summary>
    public static bool IsAudioForStoredVideoOnly(Episode stored, Episode incoming) =>
        stored.HasYouTubeIdentity() && !stored.HasSpotifyIdentity() && !stored.HasAppleIdentity() &&
        !incoming.HasYouTubeIdentity() && (incoming.HasSpotifyIdentity() || incoming.HasAppleIdentity());

    /// <summary>
    /// True when the incoming audio is <paramref name="intervalDays"/> or more calendar days after the audio of the
    /// stored video was expected (the video's release, moved by the podcast's publishing offset).
    /// </summary>
    public static bool IsAtLeastOneIntervalLater(PodcastBase podcast, Episode stored, Episode incoming, int intervalDays)
    {
        if (stored.ReleaseUtc == DateTime.MinValue || incoming.ReleaseUtc == DateTime.MinValue)
        {
            return false;
        }

        var expectedAudio = stored.ReleaseUtc - podcast.YouTubePublishingDelay();
        return DateOnly.FromDateTime(incoming.ReleaseUtc).DayNumber -
               DateOnly.FromDateTime(expectedAudio).DayNumber >= intervalDays;
    }
}
