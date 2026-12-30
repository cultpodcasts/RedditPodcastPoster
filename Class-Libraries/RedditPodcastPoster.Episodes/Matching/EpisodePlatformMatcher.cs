using System.Globalization;
using System.Text.RegularExpressions;
using RedditPodcastPoster.Episodes.Extensions;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Text.Matchers;

namespace RedditPodcastPoster.Episodes.Matching;

public sealed partial class EpisodePlatformMatcher(IEnumerable<IReleaseMatchStrategy> releaseMatchStrategies)
    : IEpisodePlatformMatcher
{
    private const int MinFuzzyTitleScore = 70;

    private readonly IReadOnlyList<IReleaseMatchStrategy> _releaseMatchStrategies = releaseMatchStrategies.ToList();
    private readonly CompareInfo _compareInfo = CultureInfo.InvariantCulture.CompareInfo;

    public bool IsMatch(
        Episode existingEpisode,
        Episode incomingEpisode,
        Regex? episodeMatchRegex,
        Podcast podcast,
        IReadOnlyList<Episode> existingEpisodes) =>
        Classify(existingEpisode, incomingEpisode, episodeMatchRegex, podcast, existingEpisodes) !=
        EpisodeMatchKind.None;

    public EpisodeMatchKind Classify(
        Episode existingEpisode,
        Episode incomingEpisode,
        Regex? episodeMatchRegex,
        Podcast podcast,
        IReadOnlyList<Episode> existingEpisodes)
    {
        if (EpisodeIdentityExtensions.SpotifyEpisodesMatch(existingEpisode, incomingEpisode))
        {
            return EpisodeMatchKind.Certain;
        }

        if (EpisodeIdentityExtensions.IncomingPlatformIdOwnedByAnotherEpisode(
                existingEpisode,
                incomingEpisode,
                existingEpisodes))
        {
            return EpisodeMatchKind.None;
        }

        if (!string.IsNullOrWhiteSpace(EpisodeServicePresence.SpotifyEpisodeId(existingEpisode)) &&
            !string.IsNullOrWhiteSpace(EpisodeServicePresence.SpotifyEpisodeId(incomingEpisode)))
        {
            return EpisodeMatchKind.None;
        }

        if (!string.IsNullOrWhiteSpace(EpisodeServicePresence.YouTubeEpisodeId(existingEpisode)) &&
            !string.IsNullOrWhiteSpace(EpisodeServicePresence.YouTubeEpisodeId(incomingEpisode)))
        {
            return Certain(EpisodeServicePresence.YouTubeEpisodeId(existingEpisode) ==
                           EpisodeServicePresence.YouTubeEpisodeId(incomingEpisode));
        }

        if (EpisodeServicePresence.AppleEpisodeId(existingEpisode) is { } existingApple &&
            EpisodeServicePresence.AppleEpisodeId(incomingEpisode) is { } incomingApple)
        {
            return Certain(existingApple == incomingApple);
        }

        return ClassifyByTitleHeuristics(existingEpisode, incomingEpisode, episodeMatchRegex, podcast);
    }

    private static EpisodeMatchKind Certain(bool matched) =>
        matched ? EpisodeMatchKind.Certain : EpisodeMatchKind.None;

    private EpisodeMatchKind ClassifyByTitleHeuristics(
        Episode existingEpisode,
        Episode incomingEpisode,
        Regex? episodeMatchRegex,
        Podcast podcast)
    {
        if (episodeMatchRegex == null)
        {
            if (string.Equals(incomingEpisode.Title, existingEpisode.Title, StringComparison.OrdinalIgnoreCase))
            {
                // Offset confidence model: title is never alone. Exact title Certain only when
                // duration and the release-strategy chain also align — otherwise months-late
                // Spotify with a recycled/shared title wrong-merges onto the wrong YouTube row.
                if (DurationsMatch(existingEpisode, incomingEpisode, titleSupported: true) &&
                    EpisodesReleaseMatch(existingEpisode, incomingEpisode, podcast))
                {
                    return EpisodeMatchKind.Certain;
                }

                // The releases cannot align for a late YouTube upload (#1806, #2076) or republished audio (#1889).
                return MatchesByLateYouTubeUpload(existingEpisode, incomingEpisode, podcast)
                    ? EpisodeMatchKind.Heuristic
                    : ByReleaselessEvidence(existingEpisode, incomingEpisode, podcast);
            }

            return ByDefaultHeuristics(existingEpisode, incomingEpisode, podcast);
        }

        Match incomingMatch;
        Match existingMatch;
        try
        {
            incomingMatch = episodeMatchRegex.Match(incomingEpisode.Title);
            existingMatch = episodeMatchRegex.Match(existingEpisode.Title);
        }
        catch (RegexMatchTimeoutException)
        {
            return ByDefaultHeuristics(existingEpisode, incomingEpisode, podcast);
        }

        // The one definition of "same episode number" (#1675): numeric, case-insensitive, shared with the YouTube finders.
        // Compare, not AreSame: an equal number with conflicting parts ("EP 6 Part 1" / "Part 2") is Different (#1837).
        var numberVerdict = EpisodeNumbers.Compare(existingEpisode.Title, incomingEpisode.Title, episodeMatchRegex);
        if (numberVerdict != EpisodeNumberVerdict.Unknown)
        {
            return Certain(numberVerdict == EpisodeNumberVerdict.Same);
        }

        if (incomingMatch.Groups["title"].Success && existingMatch.Groups["title"].Success)
        {
            var incomingTitle = incomingMatch.Groups["title"].Value;
            var existingTitle = existingMatch.Groups["title"].Value;
            if (string.Equals(incomingTitle, existingTitle, StringComparison.OrdinalIgnoreCase) ||
                _compareInfo.Compare(incomingTitle, existingTitle, CompareOptions.IgnoreSymbols) == 0)
            {
                return EpisodeMatchKind.Certain;
            }
        }

        return ByDefaultHeuristics(existingEpisode, incomingEpisode, podcast);
    }

    private EpisodeMatchKind ByDefaultHeuristics(
        Episode existingEpisode,
        Episode incomingEpisode,
        Podcast podcast) =>
        MatchesByDefaultHeuristics(existingEpisode, incomingEpisode, podcast)
            ? EpisodeMatchKind.Heuristic
            : ByReleaselessEvidence(existingEpisode, incomingEpisode, podcast);

    /// <summary>The fallbacks for one recording published far apart: no release window is consulted.</summary>
    private static EpisodeMatchKind ByReleaselessEvidence(
        Episode existingEpisode,
        Episode incomingEpisode,
        Podcast podcast)
    {
        if (MatchesByRepublishedAudio(existingEpisode, incomingEpisode, podcast))
        {
            return EpisodeMatchKind.RepublishedAudio;
        }

        return MatchesByLateVideo(existingEpisode, incomingEpisode, podcast)
            ? EpisodeMatchKind.LateVideo
            : EpisodeMatchKind.None;
    }

    /// <summary>
    /// #2298: an incoming YouTube video released more than <see cref="RepublishedAudioMatch.MinReleaseGap"/> after a
    /// stored Spotify or Apple episode that lacks YouTube, with no <c>Episode N</c> marker needed. The reverse of
    /// <see cref="MatchesByRepublishedAudio"/>, on the same title evidence and a much tighter duration
    /// (<see cref="RepublishedAudioMatch.IsSameRecordingLateVideo"/>). Not for news organisations or TV shows, whose
    /// titles recur (#1161).
    /// </summary>
    private static bool MatchesByLateVideo(
        Episode existingEpisode,
        Episode incomingEpisode,
        Podcast podcast) =>
        !podcast.CatalogueParentSameTitleMatching &&
        IsYouTubeToMissingAudioPlatformPair(incomingEpisode, existingEpisode) &&
        incomingEpisode.ReleaseUtc - existingEpisode.ReleaseUtc > RepublishedAudioMatch.MinReleaseGap &&
        RepublishedAudioMatch.IsSameRecordingLateVideo(
            incomingEpisode.Title,
            incomingEpisode.Length,
            existingEpisode.Title,
            existingEpisode.Length,
            podcast.Name);

    private bool MatchesByDefaultHeuristics(
        Episode existingEpisode,
        Episode incomingEpisode,
        Podcast podcast)
    {
        if (MatchesByFuzzyTitleAndDuration(existingEpisode, incomingEpisode, podcast))
        {
            return true;
        }

        if (MatchesByReleaseAndDuration(existingEpisode, incomingEpisode, podcast))
        {
            return true;
        }

        return MatchesByLateYouTubeUpload(existingEpisode, incomingEpisode, podcast);
    }

    /// <summary>
    /// #1889: incoming Spotify or Apple audio released more than <see cref="RepublishedAudioMatch.MinReleaseGap"/> after a
    /// stored YouTube episode that lacks that platform. No
    /// release window can hold for audio republished years later, so <see cref="RepublishedAudioMatch"/> (same title
    /// stem of three or more words, no number conflict, tight duration) stands in for it. The result is
    /// <see cref="EpisodeMatchKind.RepublishedAudio"/>: a fallback the merge scorer still guards. Audio older than the video, or
    /// within that gap of it, is not republished audio and stays behind the release gate.
    /// </summary>
    private static bool MatchesByRepublishedAudio(
        Episode existingEpisode,
        Episode incomingEpisode,
        Podcast podcast) =>
        IsYouTubeToMissingAudioPlatformPair(existingEpisode, incomingEpisode) &&
        incomingEpisode.ReleaseUtc - existingEpisode.ReleaseUtc > RepublishedAudioMatch.MinReleaseGap &&
        RepublishedAudioMatch.IsSameEpisode(
            existingEpisode.Title,
            existingEpisode.Length,
            incomingEpisode.Title,
            incomingEpisode.Length,
            podcast.Name);

    /// <summary>
    /// #1806: an incoming YouTube video uploaded long after a stored audio episode that lacks YouTube. No release
    /// window can hold for a late upload, so the shared <c>Episode N</c> marker, the same title stem and a duration in
    /// the YouTube-audio band stand in for it (<see cref="LateYouTubeUploadMatch"/>). Only this direction (a YouTube
    /// video enriching stored audio) is covered, and the result is <see cref="EpisodeMatchKind.Heuristic"/> so the
    /// merge scorer still guards it. A different YouTube id on the stored episode never reaches here (<c>Classify</c>).
    /// </summary>
    private static bool MatchesByLateYouTubeUpload(
        Episode existingEpisode,
        Episode incomingEpisode,
        Podcast podcast) =>
        IsYouTubeToMissingAudioPlatformPair(incomingEpisode, existingEpisode) &&
        LateYouTubeUploadMatch.IsSameEpisode(
            existingEpisode.Title,
            existingEpisode.Length,
            incomingEpisode.Title,
            incomingEpisode.Length,
            podcast.Name);

    private bool MatchesByFuzzyTitleAndDuration(
        Episode existingEpisode,
        Episode incomingEpisode,
        Podcast podcast)
    {
        if (!FuzzyMatcher.IsMatch(existingEpisode.Title, incomingEpisode, e => e.Title, MinFuzzyTitleScore))
        {
            return false;
        }

        if (!DurationsMatch(existingEpisode, incomingEpisode, titleSupported: true))
        {
            return false;
        }

        // Offset confidence model: fuzzy/near-exact title + duration alone must not Heuristic-match
        // a recycled title months away from the stored release (Ágora-class hole). Same release gate
        // as exact-title Certain — case/one-edit variants must not outrank byte-exact title.
        return EpisodesReleaseMatch(existingEpisode, incomingEpisode, podcast);
    }

    private bool MatchesByReleaseAndDuration(
        Episode existingEpisode,
        Episode incomingEpisode,
        Podcast podcast)
    {
        if (!EpisodesReleaseMatch(existingEpisode, incomingEpisode, podcast))
        {
            return false;
        }

        if (!DurationsMatch(existingEpisode, incomingEpisode, titleSupported: false))
        {
            return false;
        }

        // YouTube↔audio pairs: compose release/duration/title scores (same model for +/- delay).
        if (HasCrossPlatformYouTubeAudioPair(existingEpisode, incomingEpisode))
        {
            return CrossPlatformMatchScorer.MeetsMatchThreshold(
                existingEpisode,
                incomingEpisode,
                podcast);
        }

        if (podcast.YouTubePublishingDelay().Ticks < 0)
        {
            return FuzzyMatcher.IsMatch(existingEpisode.Title, incomingEpisode, e => e.Title, MinFuzzyTitleScore);
        }

        return true;
    }

    private bool EpisodesReleaseMatch(
        Episode existingEpisode,
        Episode incomingEpisode,
        Podcast podcast)
    {
        var context = new ReleaseMatchContext(podcast, existingEpisode, incomingEpisode);

        foreach (var strategy in _releaseMatchStrategies)
        {
            var result = strategy.Evaluate(context);
            if (result.HasValue)
            {
                return result.Value;
            }
        }

        return false;
    }

    private static bool DurationsMatch(
        Episode existingEpisode,
        Episode incomingEpisode,
        bool titleSupported)
    {
        var tolerance = GetDurationTolerance(existingEpisode, incomingEpisode, titleSupported);
        return Math.Abs((existingEpisode.Length - incomingEpisode.Length).Ticks) < tolerance.Ticks;
    }

    private static TimeSpan GetDurationTolerance(
        Episode existingEpisode,
        Episode incomingEpisode,
        bool titleSupported)
    {
        if (HasCrossPlatformYouTubeAudioPair(existingEpisode, incomingEpisode))
        {
            return EpisodeDurationTolerance.ForYouTubeAudioPair(
                existingEpisode.Length,
                incomingEpisode.Length,
                titleSupported);
        }

        return EpisodeDurationTolerance.SamePlatform;
    }

    private static bool HasCrossPlatformYouTubeAudioPair(Episode existingEpisode, Episode incomingEpisode)
    {
        return IsYouTubeToMissingAudioPlatformPair(existingEpisode, incomingEpisode) ||
               IsYouTubeToMissingAudioPlatformPair(incomingEpisode, existingEpisode);
    }

    /// <summary>
    /// YouTube-authority side paired with an audio-only side that supplies a platform the YouTube
    /// side still lacks. YouTube may already have Apple when Spotify arrives (or vice versa).
    /// </summary>
    private static bool IsYouTubeToMissingAudioPlatformPair(Episode youTubeSide, Episode audioSide)
    {
        if (!youTubeSide.HasYouTubeIdentity() || audioSide.HasYouTubeIdentity())
        {
            return false;
        }

        var bringsSpotify = audioSide.HasSpotifyIdentity() && !youTubeSide.HasSpotifyIdentity();
        var bringsApple = audioSide.HasAppleIdentity() && !youTubeSide.HasAppleIdentity();
        return bringsSpotify || bringsApple;
    }

    /// <summary>
    /// Calendar-day gate for catalogue title-containment short-circuits
    /// (<see cref="SelectReleaseAlignedTitleMatch"/>). Uses
    /// <see cref="EpisodeReleaseTolerance.GetSpotifyCatalogueDayTolerance"/> only — not the
    /// 14-day tick bridge — so title containment cannot attach a wrong-week Spotify row.
    /// Exact-title Certain uses <see cref="EpisodesReleaseMatch"/> (full strategy chain), not this helper.
    /// </summary>
    internal static bool CalendarDaysWithinSpotifyCatalogueDayTolerance(
        DateTime left,
        DateTime right,
        Podcast podcast)
    {
        if (left == DateTime.MinValue || right == DateTime.MinValue)
        {
            return false;
        }

        var dayTolerance = EpisodeReleaseTolerance.GetSpotifyCatalogueDayTolerance(podcast);
        return Math.Abs(
                   DateOnly.FromDateTime(left).DayNumber -
                   DateOnly.FromDateTime(right).DayNumber) <=
               dayTolerance;
    }

}
