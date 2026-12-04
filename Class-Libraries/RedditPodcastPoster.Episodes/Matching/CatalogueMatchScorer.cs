using System.Net;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Text.Matchers;

namespace RedditPodcastPoster.Episodes.Matching;

/// <summary>
/// Multi-criteria score for YouTube-discovered Spotify/Apple catalogue enrichment.
/// Signals add; match when total ≥ <see cref="MatchThreshold"/>.
/// Duration within the proportional band plus same-calendar-day release alone stays below
/// threshold (Aug 2026 wrong-attach protection) unless the lengths are also
/// <see cref="NearExactDurationTolerance"/>-near — then
/// <see cref="NearExactDurationPoints"/> lifts duration+same-day to the threshold so
/// YouTube-authority shows with disjoint marketing titles but near-identical audio/video
/// length still enrich (aligned in spirit with <see cref="CrossPlatformMatchScorer"/>
/// duration+same-day = 60, without awarding same-day-alone credit to merely in-band lengths).
/// Title, description, subject, recognised-guest, or shared proper-noun similarity also supply the
/// remaining confidence. Duration + same-calendar-day + one shared subject/guest/proper-noun (15)
/// clears the threshold without a title match; a name credited as a shared guest is excluded from
/// shared-subject points and from proper-noun points so the same phrase is not counted twice.
/// Proper nouns are taken from descriptions only (not titles — Title Case marketing titles are not
/// reliable casing signals).
/// When either side lacks duration (e.g. Apple omitting <c>durationInMilliseconds</c>),
/// duration points are skipped and duration band is not a hard fail — release window plus
/// title/description/subjects must still clear the threshold (release alone cannot).
/// When both sides have duration but the gap exceeds the band (YouTube clip of a longer
/// multi-segment Apple/Spotify episode), duration points are also skipped rather than
/// zeroing the whole score — same-day/in-window release plus a strong description match
/// can still clear the threshold via <see cref="MissingDurationDescriptionBridgePoints"/>.
/// When both sides have duration inside the band, the allowed gap is
/// <c>max(<see cref="DurationBandFloor"/>, <see cref="DurationBandProportionOfShorter"/> × shorter)</c>
/// so long Apple cuts with a few minutes of ads still match while short episodes keep a
/// five-minute floor (Aug 2026: long YouTube cut vs slightly longer Apple audio).
/// Spotify and Apple catalogue items are both windowed on calendar days, not elapsed hours,
/// because audio slots and YouTube publishes on the same day can be far more than twelve hours apart.
/// When descriptions fuzzy-match, audio rows within
/// <see cref="EpisodeReleaseTolerance.YouTubeAuthorityToAudioReleaseConsiderationThreshold"/> of a
/// delay-adjusted probe are still admitted (Aug 2026: YouTube clip of same-day longer Apple episode
/// while Released was shifted back by the publishing delay).
/// When the caller supplies the unshifted YouTube publish (<c>youTubePublished</c>), an audio row that is
/// already inside the one-day window of the delay-adjusted probe also earns
/// <see cref="SameCalendarDayReleasePoints"/> when it shares a calendar day with that raw YouTube publish:
/// a fixed publishing delay can push the expected audio release across midnight onto the previous day
/// even though audio and video went out the same day (Oct 2026: YouTube 04:00 UTC − 7h delay → expected
/// audio 21:00 the day before, audio at 09:00–13:00 the YouTube day). That raw-publish-day credit is gated
/// (see <see cref="QualifiesForRawPublishDayCredit"/>): lengths must be
/// <see cref="NearExactDurationTolerance"/>-near, and the raw publish must be later than the probe and on a
/// later calendar day (a positive delay that crossed midnight backwards). Short clips, merely in-band lengths
/// and negative delays get nothing new. When that midnight-crossing delay applies, same-day credit is
/// <em>only</em> via raw-publish-day qualification — matching the probe's calendar day alone must not upgrade
/// previous-day audio against a next-day YouTube-only video (#1144). On a score tie,
/// <see cref="SelectBestMatch"/> prefers the row that earned that credit over closeness to the shifted probe.
/// Title evidence (#1445): when the title scores zero and duration is out of band, only a shorter YouTube clip of
/// longer audio (or a missing duration) whose non-boilerplate description matches may carry the match; in-band
/// candidates keep the multi-criteria rules, except that when <c>titlePoints == 0</c>, <c>descriptionPoints == 0</c>,
/// and <c>releasePoints &lt; SameCalendarDayReleasePoints</c> (weak in-window release), curated guests, subjects, and
/// description-extracted proper nouns are all withheld so weak-window zero-title/zero-description rows never reach
/// <see cref="MatchThreshold"/> (withholding those tips rather than returning <c>0</c> preserves the 45/50
/// duration-plus-weak-window score contract, #1657). In <see cref="SelectBestMatch"/>, when any non-conflicting
/// candidate in the supplied candidate list has an identical normalised title (case-insensitive) — show-wide, not
/// limited to release-window-admitted rows, so a shifted probe cannot let a zero-title row steal the match — a
/// zero-title-evidence candidate cannot win (#1657). Titles carrying
/// conflicting part or episode numbers (<see cref="EpisodeTitlePartMarkers"/>) score zero. Description and
/// proper-noun overlap ignore the show's repeated boilerplate when the caller supplies a
/// <see cref="CatalogueDescriptionBoilerplate"/>, and the description bridge only applies when the YouTube probe is
/// the shorter side (a clip of longer audio) or a duration is missing.
/// </summary>
public static class CatalogueMatchScorer
{
    public const int MatchThreshold = 60;

    public const int DurationWithinBandPoints = 30;
    public const int SameCalendarDayReleasePoints = 25;
    /// <summary>
    /// Extra confidence when both lengths are within <see cref="NearExactDurationTolerance"/>.
    /// With same-calendar-day release: 30 + 25 + 5 = <see cref="MatchThreshold"/>.
    /// Weak in-window release alone still stays below (30 + 15 + 5 = 50).
    /// </summary>
    public const int NearExactDurationPoints = 5;
    public const int WeakInWindowReleasePoints = 15;
    public const int ExactTitlePoints = 25;
    public const int FuzzyTitlePoints = 25;
    public const int SubstringTitlePoints = 20;
    public const int FuzzyDescriptionPoints = FuzzyTitlePoints;
    public const int SingleSharedSubjectPoints = 15;
    public const int MultipleSharedSubjectPoints = 25;
    public const int SingleSharedGuestPoints = 15;
    public const int MultipleSharedGuestPoints = 25;
    public const int SingleSharedProperNounPoints = 15;
    public const int MultipleSharedProperNounPoints = 25;

    /// <summary>
    /// Absolute length delta that qualifies for <see cref="NearExactDurationPoints"/>
    /// (stricter than the five-minute / proportional in-band window; comparison is
    /// strict <c>&lt;</c>). Covers Apple millisecond rounding vs whole-second
    /// YouTube/Spotify lengths. The 30s value intentionally matches
    /// <c>EpisodePlatformMatcher.CatalogueTimeDifferenceThreshold</c> (same knob
    /// family for catalogue length proximity) — keep both aligned when changing.
    /// </summary>
    public static readonly TimeSpan NearExactDurationTolerance = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Extra confidence when duration did not contribute (missing or out-of-band) but description
    /// and release-window signals both fire — YouTube segment of a longer multi-topic audio episode.
    /// With weak in-window release (15) + description (25) + bridge (20) = threshold.
    /// </summary>
    public const int MissingDurationDescriptionBridgePoints = 20;

    /// <summary>Minimum absolute duration gap allowed when both sides report length.</summary>
    public static readonly TimeSpan DurationBandFloor = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Fraction of the shorter duration added on top of <see cref="DurationBandFloor"/> for long episodes.
    /// </summary>
    public const double DurationBandProportionOfShorter = 0.10;

    private const int MinFuzzyTitleScore = 65;
    private const int MinFuzzyDescriptionScore = 70;
    private const int DescriptionCompareMaxChars = 500;

    /// <summary>
    /// Allowed absolute duration delta when both sides have length:
    /// <c>max(DurationBandFloor, DurationBandProportionOfShorter × shorter)</c>.
    /// </summary>
    public static TimeSpan GetDurationBand(TimeSpan left, TimeSpan right)
    {
        var shorter = left <= right ? left : right;
        if (shorter <= TimeSpan.Zero)
        {
            return DurationBandFloor;
        }

        var proportional = TimeSpan.FromTicks((long)(shorter.Ticks * DurationBandProportionOfShorter));
        return proportional > DurationBandFloor ? proportional : DurationBandFloor;
    }

    /// <summary>
    /// Scores a probe against a catalogue candidate within the YouTube-discovered release window.
    /// When both sides have duration inside the proportional band, awards duration points; when the gap
    /// exceeds the band (or either side lacks duration), skips duration points so description/title
    /// evidence can still match a longer multi-segment audio episode.
    /// Audio rows more than a calendar-day from the delay-adjusted probe are admitted only when
    /// descriptions fuzzy-match (YouTube upload same day as Apple while probe was shifted by delay).
    /// </summary>
    public static int Score(
        Episode probe,
        Episode catalogueItem,
        CatalogueSubjectScoreFilters? subjectFilters = null,
        DateTime? youTubePublished = null,
        CatalogueDescriptionBoilerplate? boilerplate = null)
    {
        if (EpisodeTitlePartMarkers.Conflict(probe.Title, catalogueItem.Title))
        {
            return 0;
        }

        var probeHasDuration = probe.Length > TimeSpan.Zero;
        var catalogueHasDuration = catalogueItem.Length > TimeSpan.Zero;
        var durationInBand = false;
        var durationNearExact = false;

        if (probeHasDuration && catalogueHasDuration)
        {
            var durationDeltaTicks = Math.Abs((catalogueItem.Length - probe.Length).Ticks);
            var band = GetDurationBand(probe.Length, catalogueItem.Length);
            if (durationDeltaTicks < band.Ticks)
            {
                durationInBand = true;
                durationNearExact = durationDeltaTicks < NearExactDurationTolerance.Ticks;
            }
        }

        if (probe.ReleaseUtc == DateTime.MinValue)
        {
            return 0;
        }

        boilerplate ??= CatalogueDescriptionBoilerplate.None;
        var probeDescription = boilerplate.Strip(probe.Description);
        var catalogueDescription = boilerplate.Strip(catalogueItem.Description);
        var descriptionPoints = ScoreDescription(probeDescription, catalogueDescription);
        var probeIsShorterOrDurationMissing =
            !(probeHasDuration && catalogueHasDuration) || probe.Length < catalogueItem.Length;

        // Title evidence (#1445): with no title signal and duration out of band, only a clip of longer audio
        // (or a missing duration) whose non-boilerplate description matches may carry the match.
        var titlePoints = ScoreTitle(probe.Title, catalogueItem.Title);
        if (titlePoints == 0 && !durationInBand && !(probeIsShorterOrDurationMissing && descriptionPoints > 0))
        {
            return 0;
        }
        var releasePoints = ScoreRelease(probe.ReleaseUtc, catalogueItem, youTubePublished, durationNearExact);
        if (releasePoints == 0 &&
            descriptionPoints > 0 &&
            IsWithinDescriptionAlignedReleaseConsideration(probe.ReleaseUtc, catalogueItem))
        {
            releasePoints = WeakInWindowReleasePoints;
        }

        if (releasePoints == 0)
        {
            return 0;
        }

        var score = durationInBand ? DurationWithinBandPoints : 0;
        if (durationNearExact)
        {
            score += NearExactDurationPoints;
        }

        score += releasePoints;
        score += titlePoints;
        score += descriptionPoints;
        // Weak-window guard (#1657): without title or description evidence, an adjacent-day (weak in-window)
        // release must not clear the threshold on shared proper nouns/subjects/guests alone.
        if (titlePoints > 0 || descriptionPoints > 0 || releasePoints >= SameCalendarDayReleasePoints)
        {
            var sharedGuestNames = SharedCanonicalNames(probe.Guests, catalogueItem.Guests);
            score += ScoreFromSharedNameCount(
                sharedGuestNames.Count,
                SingleSharedGuestPoints,
                MultipleSharedGuestPoints);
            // One tip per recognised name: shared guests are not also credited as shared subjects.
            score += ScoreSubjects(probe.Subjects, catalogueItem.Subjects, subjectFilters, sharedGuestNames);
            score += ScoreProperNouns(probe, catalogueItem, probeDescription, catalogueDescription, subjectFilters);
        }

        // Bridge only for a YouTube clip of longer audio (or a missing duration): audio shorter than the video
        // and out of band is a different episode, not a segment of it (#1445).
        if (!durationInBand && probeIsShorterOrDurationMissing && descriptionPoints > 0 && releasePoints > 0)
        {
            score += MissingDurationDescriptionBridgePoints;
        }

        return score;
    }

    public static bool MeetsMatchThreshold(
        Episode probe,
        Episode catalogueItem,
        CatalogueSubjectScoreFilters? subjectFilters = null,
        DateTime? youTubePublished = null,
        CatalogueDescriptionBoilerplate? boilerplate = null) =>
        Score(probe, catalogueItem, subjectFilters, youTubePublished, boilerplate) >= MatchThreshold;

    public static int CountSharedSubjects(
        IEnumerable<string>? left,
        IEnumerable<string>? right,
        CatalogueSubjectScoreFilters? filters = null)
    {
        var leftSet = FilterSubjectNames(left, filters);
        if (leftSet.Count == 0)
        {
            return 0;
        }

        var rightSet = FilterSubjectNames(right, filters);
        if (rightSet.Count == 0)
        {
            return 0;
        }

        return leftSet.Count(rightSet.Contains);
    }

    /// <summary>
    /// Selects the highest-scoring candidate at or above <see cref="MatchThreshold"/>.
    /// When any non-conflicting candidate in <paramref name="candidates"/> has an identical normalised title
    /// (case-insensitive) to <paramref name="probe"/> — checked across the whole candidate slice rather than
    /// only release-window-admitted rows so a shifted probe cannot let a zero-title row steal the match —
    /// candidates with zero title score are skipped (failing safe toward a miss on recurring-title shows, #1657).
    /// On a score tie, an exact normalised title (case-insensitive) beats a fuzzy or substring title match (#1657).
    /// </summary>
    public static Episode? SelectBestMatch(
        Episode probe,
        IEnumerable<Episode> candidates,
        CatalogueSubjectScoreFilters? subjectFilters = null,
        DateTime? youTubePublished = null,
        CatalogueDescriptionBoilerplate? boilerplate = null)
    {
        var candidateList = candidates as IList<Episode> ?? candidates.ToList();
        var probeNormalisedTitle = EpisodeTitleMatch.Normalise(probe.Title);
        var hasIdenticalTitleCandidate = HasIdenticalTitleCandidate(probe, candidateList);

        Episode? best = null;
        var bestScore = 0;
        var bestExactTitle = false;
        var bestSharedSubjects = -1;
        var bestRawPublishDay = false;
        var bestDurationDelta = long.MaxValue;
        var bestReleaseDelta = long.MaxValue;

        foreach (var candidate in candidateList)
        {
            if (hasIdenticalTitleCandidate && ScoreTitle(probe.Title, candidate.Title) == 0)
            {
                continue;
            }

            var score = Score(probe, candidate, subjectFilters, youTubePublished, boilerplate);
            if (score < MatchThreshold)
            {
                continue;
            }

            var exactTitle = probeNormalisedTitle.Length > 0 &&
                string.Equals(
                    EpisodeTitleMatch.Normalise(candidate.Title),
                    probeNormalisedTitle,
                    StringComparison.OrdinalIgnoreCase);
            var sharedSubjects = CountSharedSubjects(probe.Subjects, candidate.Subjects, subjectFilters);
            var durationDelta = probe.Length > TimeSpan.Zero && candidate.Length > TimeSpan.Zero
                ? Math.Abs((candidate.Length - probe.Length).Ticks)
                : long.MaxValue;
            var releaseDelta = probe.ReleaseUtc == DateTime.MinValue
                ? long.MaxValue
                : Math.Abs((candidate.ReleaseUtc - probe.ReleaseUtc).Ticks);
            // On a tie, audio on the raw YouTube publish day (with near-exact length) beats a row that is merely
            // closer to the delay-shifted probe, which on a daily show is usually the previous day's episode.
            var rawPublishDay = QualifiesForRawPublishDayCredit(
                probe.ReleaseUtc,
                candidate,
                youTubePublished,
                durationDelta < NearExactDurationTolerance.Ticks);

            var sameScoreAndExact = score == bestScore && exactTitle == bestExactTitle;
            var tied = sameScoreAndExact && sharedSubjects == bestSharedSubjects;
            if (best == null ||
                score > bestScore ||
                (score == bestScore && exactTitle && !bestExactTitle) ||
                (sameScoreAndExact && sharedSubjects > bestSharedSubjects) ||
                (tied && rawPublishDay && !bestRawPublishDay) ||
                (tied && rawPublishDay == bestRawPublishDay && durationDelta < bestDurationDelta) ||
                (tied &&
                 rawPublishDay == bestRawPublishDay &&
                 durationDelta == bestDurationDelta &&
                 releaseDelta < bestReleaseDelta))
            {
                best = candidate;
                bestScore = score;
                bestExactTitle = exactTitle;
                bestSharedSubjects = sharedSubjects;
                bestRawPublishDay = rawPublishDay;
                bestDurationDelta = durationDelta;
                bestReleaseDelta = releaseDelta;
            }
        }

        return best;
    }

    /// <summary>
    /// Spotify and Apple both publish audio on the show's own schedule, which routinely sits more than
    /// twelve hours from the YouTube publish the probe is derived from (Aug 2026 The Indo Daily: audio at
    /// 00:05, YouTube at 18:15 the same day). Both are compared on calendar days rather than elapsed hours.
    /// </summary>
    private static bool IsAudioCatalogueItem(Episode catalogueItem) =>
        !string.IsNullOrWhiteSpace(EpisodeServicePresence.SpotifyEpisodeId(catalogueItem)) ||
        EpisodeServicePresence.AppleEpisodeId(catalogueItem) is > 0;

    /// <summary>
    /// Whether an audio row earns same-day credit from the unshifted YouTube publish rather than the delay-adjusted
    /// probe. Requires: an audio catalogue row inside the delay-adjusted one-day window; near-exact lengths (the
    /// #1133 within-<see cref="NearExactDurationTolerance"/> rule, so clips and merely in-band lengths cannot take
    /// the audio); a raw publish later than the probe and on a later calendar day (a positive delay that crossed
    /// midnight backwards — negative delays get nothing new); and the audio dated the raw publish day.
    /// </summary>
    private static bool QualifiesForRawPublishDayCredit(
        DateTime probeRelease,
        Episode catalogueItem,
        DateTime? youTubePublished,
        bool durationNearExact)
    {
        if (!durationNearExact ||
            youTubePublished is not { } published ||
            published == DateTime.MinValue ||
            probeRelease == DateTime.MinValue ||
            published <= probeRelease ||
            !IsAudioCatalogueItem(catalogueItem))
        {
            return false;
        }

        var publishedDate = DateOnly.FromDateTime(published);
        if (publishedDate <= DateOnly.FromDateTime(probeRelease) ||
            publishedDate != DateOnly.FromDateTime(catalogueItem.ReleaseUtc))
        {
            return false;
        }

        // The raw YouTube publish only upgrades a row the delay-adjusted window already admitted,
        // so long delays (days/weeks) never let a same-day-as-YouTube neighbour in on its own.
        return EpisodeReleaseTolerance.AudioCatalogueReleaseMatches(
            catalogueItem.ReleaseUtc,
            probeRelease,
            toleranceTicks: 0,
            podcast: null);
    }

    private static int ScoreRelease(
        DateTime probeRelease,
        Episode catalogueItem,
        DateTime? youTubePublished,
        bool durationNearExact)
    {
        if (IsAudioCatalogueItem(catalogueItem))
        {
            if (EpisodeReleaseTolerance.AudioCatalogueReleaseMatches(
                    catalogueItem.ReleaseUtc,
                    probeRelease,
                    toleranceTicks: 0,
                    podcast: null))
            {
                var probeDate = DateOnly.FromDateTime(probeRelease);
                var catalogueDate = DateOnly.FromDateTime(catalogueItem.ReleaseUtc);
                if (QualifiesForRawPublishDayCredit(
                        probeRelease, catalogueItem, youTubePublished, durationNearExact))
                {
                    return SameCalendarDayReleasePoints;
                }

                // Positive delay crossed midnight backwards: do not treat probe-day audio as same-day
                // (that would attach a next-day YouTube-only video to the previous day's episode — #1144).
                var withholdProbeDaySameDay =
                    youTubePublished is { } published &&
                    published != DateTime.MinValue &&
                    DateOnly.FromDateTime(published) > probeDate;

                return probeDate == catalogueDate && !withholdProbeDaySameDay
                    ? SameCalendarDayReleasePoints
                    : WeakInWindowReleasePoints;
            }

            return 0;
        }

        var delta = Math.Abs((catalogueItem.ReleaseUtc - probeRelease).Ticks);
        if (delta < TimeSpan.FromHours(12).Ticks)
        {
            return EpisodeReleaseTolerance.AreCrossPlatformReleasesOnSameCalendarDay(
                       catalogueItem.ReleaseUtc,
                       probeRelease)
                ? SameCalendarDayReleasePoints
                : WeakInWindowReleasePoints;
        }

        return 0;
    }

    /// <summary>
    /// Wider audio window used only when descriptions already fuzzy-match — covers delay-shifted
    /// probes vs same-YouTube-day Apple/Spotify rows without reopening wrong-week title-only attaches.
    /// </summary>
    private static bool IsWithinDescriptionAlignedReleaseConsideration(
        DateTime probeRelease,
        Episode catalogueItem)
    {
        if (!IsAudioCatalogueItem(catalogueItem))
        {
            return false;
        }

        return EpisodeReleaseTolerance.AudioCatalogueReleaseMatches(
            catalogueItem.ReleaseUtc,
            probeRelease,
            EpisodeReleaseTolerance.YouTubeAuthorityToAudioReleaseConsiderationThreshold.Ticks,
            podcast: null);
    }

    private static bool HasIdenticalTitleCandidate(Episode probe, IEnumerable<Episode> candidates)
    {
        var probeTitle = EpisodeTitleMatch.Normalise(probe.Title);
        if (probeTitle.Length == 0)
        {
            return false;
        }

        return candidates.Any(c =>
            !EpisodeTitlePartMarkers.Conflict(probe.Title, c.Title) &&
            string.Equals(
                EpisodeTitleMatch.Normalise(c.Title),
                probeTitle,
                StringComparison.OrdinalIgnoreCase));
    }

    private static int ScoreTitle(string probeTitle, string catalogueTitle)
    {
        var left = WebUtility.HtmlDecode(probeTitle.Trim());
        var right = WebUtility.HtmlDecode(catalogueTitle.Trim());
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
        {
            return 0;
        }

        if (left.Equals(right, StringComparison.OrdinalIgnoreCase))
        {
            return ExactTitlePoints;
        }

        if (left.Contains(right, StringComparison.OrdinalIgnoreCase) ||
            right.Contains(left, StringComparison.OrdinalIgnoreCase))
        {
            return SubstringTitlePoints;
        }

        if (FuzzyMatcher.IsMatch(left, new Episode { Title = right }, e => e.Title, MinFuzzyTitleScore))
        {
            return FuzzyTitlePoints;
        }

        return 0;
    }

    private static int ScoreDescription(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
        {
            return 0;
        }

        var leftSample = TruncateForFuzzyCompare(left);
        var rightSample = TruncateForFuzzyCompare(right);
        return FuzzyMatcher.IsMatch(leftSample, rightSample, s => s, MinFuzzyDescriptionScore)
            ? FuzzyDescriptionPoints
            : 0;
    }

    private static int ScoreSubjects(
        IEnumerable<string>? left,
        IEnumerable<string>? right,
        CatalogueSubjectScoreFilters? filters,
        IReadOnlySet<string>? excludeNames = null)
    {
        var leftSet = FilterSubjectNames(left, filters);
        var rightSet = FilterSubjectNames(right, filters);
        if (excludeNames is { Count: > 0 })
        {
            leftSet.RemoveWhere(excludeNames.Contains);
            rightSet.RemoveWhere(excludeNames.Contains);
        }

        if (leftSet.Count == 0 || rightSet.Count == 0)
        {
            return 0;
        }

        return ScoreFromSharedNameCount(
            leftSet.Count(rightSet.Contains),
            SingleSharedSubjectPoints,
            MultipleSharedSubjectPoints);
    }

    private static int ScoreFromSharedNameCount(int shared, int singlePoints, int multiplePoints) =>
        shared switch
        {
            >= 2 => multiplePoints,
            1 => singlePoints,
            _ => 0
        };

    private static HashSet<string> SharedCanonicalNames(IEnumerable<string>? left, IEnumerable<string>? right)
    {
        var leftSet = CanonicalNames(left);
        if (leftSet.Count == 0)
        {
            return leftSet;
        }

        leftSet.IntersectWith(CanonicalNames(right));
        return leftSet;
    }

    private static int ScoreProperNouns(
        Episode probe,
        Episode catalogueItem,
        string? probeDescription,
        string? catalogueDescription,
        CatalogueSubjectScoreFilters? subjectFilters)
    {
        var exclude = FilterSubjectNames(probe.Subjects, subjectFilters)
            .Concat(FilterSubjectNames(catalogueItem.Subjects, subjectFilters))
            .Concat(CanonicalNames(probe.Guests))
            .Concat(CanonicalNames(catalogueItem.Guests));
        var shared = ProperNounExtractor.Shared(
            probeDescription,
            catalogueDescription,
            exclude);
        return shared.Count switch
        {
            >= 2 => MultipleSharedProperNounPoints,
            1 => SingleSharedProperNounPoints,
            _ => 0
        };
    }

    public static int CountSharedGuestNames(IEnumerable<string>? left, IEnumerable<string>? right)
    {
        var leftSet = CanonicalNames(left);
        if (leftSet.Count == 0)
        {
            return 0;
        }

        var rightSet = CanonicalNames(right);
        if (rightSet.Count == 0)
        {
            return 0;
        }

        return leftSet.Count(rightSet.Contains);
    }

    private static HashSet<string> CanonicalNames(IEnumerable<string>? names) =>
        (names ?? [])
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => n.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static HashSet<string> FilterSubjectNames(
        IEnumerable<string>? names,
        CatalogueSubjectScoreFilters? filters)
    {
        var ignored = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(filters?.DefaultSubject))
        {
            ignored.Add(filters.DefaultSubject);
        }

        if (filters?.IgnoredSubjects != null)
        {
            foreach (var name in filters.IgnoredSubjects)
            {
                if (!string.IsNullOrWhiteSpace(name))
                {
                    ignored.Add(name);
                }
            }
        }

        return (names ?? [])
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => n.Trim())
            .Where(n => !n.StartsWith('_'))
            .Where(n => !ignored.Contains(n))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static string TruncateForFuzzyCompare(string value)
    {
        var trimmed = value.Trim();
        return trimmed.Length <= DescriptionCompareMaxChars
            ? trimmed
            : trimmed[..DescriptionCompareMaxChars];
    }
}

/// <summary>
/// Filters applied when scoring subject overlap for catalogue matching.
/// </summary>
public sealed record CatalogueSubjectScoreFilters(
    string? DefaultSubject = null,
    IReadOnlyList<string>? IgnoredSubjects = null);
