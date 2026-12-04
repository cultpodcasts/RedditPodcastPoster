using FluentAssertions;
using RedditPodcastPoster.Episodes.Matching;
using RedditPodcastPoster.Episodes.TestSupport;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;

namespace RedditPodcastPoster.Episodes.Tests.BusinessRules.Matching;

/// <summary>
/// #1657 regression rules: a YouTube-first episode whose exact-title audio lands the following day
/// must not lose to an unrelated-title audio row from the previous day, exact titles must outrank
/// fuzzy/containing variants, and a zero-title-evidence candidate must not win on in-band duration
/// plus weak release window plus a shared proper noun or when an identical-title candidate exists
/// in the show.
/// </summary>
public class CatalogueExactTitleAndWeakWindowRules
{
    // Both deltas sit inside the 5-minute duration band (> 30s near-exact tolerance) as in the #1657 incident.
    private static readonly TimeSpan CorrectAudioDelta = TimeSpan.FromSeconds(-61);
    private static readonly TimeSpan WrongAudioDelta = TimeSpan.FromSeconds(100);
    private static readonly TimeSpan ProbeTimeOfDay = new(23, 0, 7);
    private static readonly TimeSpan CorrectAppleTimeOfDay = new(22, 3, 40);
    private static readonly TimeSpan WrongAppleTimeOfDay = new(21, 21, 48);

    private const string SharedProperNounA = "Marcus Vance";
    private const string SharedProperNounB = "Helena Brooks";

    private readonly DomainTestFixture _fixture = new();
    private readonly IEpisodePlatformMatcher _matcher = EpisodeDomainTestServices.CreatePlatformMatcher();

    public static TheoryData<bool> AudioPlatforms() =>
        new()
        {
            true,
            false
        };

    [Theory(DisplayName =
        "When enriching a YouTube-discovered episode with an uppercase title and the exact-title audio " +
        "(in mixed case) lands the next day (~23h later), FindCatalogueMatchByLength selects the exact-title " +
        "audio over a previous-day (-26h) different-title candidate sharing proper nouns, on both Spotify and Apple.")]
    [MemberData(nameof(AudioPlatforms))]
    public void uppercase_youtube_probe_matches_next_day_exact_title_audio_over_previous_day_wrong_title(
        bool isSpotify)
    {
        // Arrange
        var baseTitle = _fixture.CreateShortTitle();
        var wrongTitle = _fixture.CreateTitleWithNoCatalogueTitleEvidenceAgainst(baseTitle);
        var probeLength = CreateBaseDuration();
        var probeDesc = CreateLowercaseDescription(SharedProperNounA, SharedProperNounB);
        var wrongDesc = CreateDivergentLowercaseDescription(probeDesc, SharedProperNounA, SharedProperNounB);
        var probe = CreateYouTubeProbe(
            baseTitle.ToUpperInvariant(),
            probeDesc,
            probeLength);
        var correctAudio = CreateAudioCandidate(
            isSpotify,
            baseTitle,
            CreateLowercaseDescription(),
            probeLength + CorrectAudioDelta,
            dayOffset: -2,
            appleTimeOfDay: CorrectAppleTimeOfDay);
        var wrongAudio = CreateAudioCandidate(
            isSpotify,
            wrongTitle,
            wrongDesc,
            probeLength + WrongAudioDelta,
            dayOffset: -4,
            appleTimeOfDay: WrongAppleTimeOfDay);
        var podcast = _fixture.CreatePodcast();

        // Act
        var matched = _matcher.FindCatalogueMatchByLength(
            probe,
            [wrongAudio, correctAudio],
            podcast,
            episodeMatchRegex: null,
            new CatalogueMatchByLengthOptions(
                EnrichingYouTubeDiscoveredEpisode: true,
                YouTubePublished: probe.ReleaseUtc));

        // Assert
        matched.Should().BeSameAs(correctAudio);
    }

    [Theory(DisplayName =
        "When a candidate has zero title evidence and sits on an adjacent calendar day (weak in-window release), " +
        "in-band duration plus one shared proper noun in divergent descriptions must stay below the match threshold " +
        "and not attach, on both Spotify and Apple.")]
    [MemberData(nameof(AudioPlatforms))]
    public void zero_title_evidence_on_weak_window_with_in_band_duration_and_one_proper_noun_stays_below_threshold(
        bool isSpotify)
    {
        // Arrange
        var probeTitle = _fixture.CreateShortTitle();
        var wrongTitle = _fixture.CreateTitleWithNoCatalogueTitleEvidenceAgainst(probeTitle);
        var probeLength = CreateBaseDuration();
        var probeDesc = CreateLowercaseDescription(SharedProperNounA);
        var wrongDesc = CreateDivergentLowercaseDescription(probeDesc, SharedProperNounA);
        var probe = CreateYouTubeProbe(
            probeTitle,
            probeDesc,
            probeLength);
        var wrongAudio = CreateAudioCandidate(
            isSpotify,
            wrongTitle,
            wrongDesc,
            probeLength + WrongAudioDelta,
            dayOffset: -4,
            appleTimeOfDay: WrongAppleTimeOfDay);
        var podcast = _fixture.CreatePodcast();

        // Act
        var score = CatalogueMatchScorer.Score(probe, wrongAudio, youTubePublished: probe.ReleaseUtc);
        var meetsThreshold = CatalogueMatchScorer.MeetsMatchThreshold(
            probe, wrongAudio, youTubePublished: probe.ReleaseUtc);
        var matched = _matcher.FindCatalogueMatchByLength(
            probe,
            [wrongAudio],
            podcast,
            episodeMatchRegex: null,
            new CatalogueMatchByLengthOptions(
                EnrichingYouTubeDiscoveredEpisode: true,
                YouTubePublished: probe.ReleaseUtc));

        // Assert
        score.Should().BeLessThan(CatalogueMatchScorer.MatchThreshold);
        meetsThreshold.Should().BeFalse();
        matched.Should().BeNull();
    }

    [Theory(DisplayName =
        "In CatalogueMatchScorer.SelectBestMatch, an identical-title audio episode within one day of the " +
        "YouTube publish beats a zero-title-evidence candidate even when the zero-title row shares a calendar " +
        "day and multiple proper nouns with the probe, on both Spotify and Apple.")]
    [MemberData(nameof(AudioPlatforms))]
    public void scorer_prefers_next_day_identical_title_audio_over_same_day_zero_title_candidate(
        bool isSpotify)
    {
        // Arrange
        var baseTitle = _fixture.CreateShortTitle();
        var wrongTitle = _fixture.CreateTitleWithNoCatalogueTitleEvidenceAgainst(baseTitle);
        var probeLength = CreateBaseDuration();
        var probeDesc = CreateLowercaseDescription(SharedProperNounA, SharedProperNounB);
        var wrongDesc = CreateDivergentLowercaseDescription(probeDesc, SharedProperNounA, SharedProperNounB);
        var probe = CreateYouTubeProbe(
            baseTitle.ToUpperInvariant(),
            probeDesc,
            probeLength);
        var correctAudio = CreateAudioCandidate(
            isSpotify,
            baseTitle,
            CreateLowercaseDescription(),
            probeLength + CorrectAudioDelta,
            dayOffset: -2,
            appleTimeOfDay: CorrectAppleTimeOfDay);
        var sameDayWrongAudio = CreateAudioCandidate(
            isSpotify,
            wrongTitle,
            wrongDesc,
            probeLength + WrongAudioDelta,
            dayOffset: -3,
            appleTimeOfDay: _fixture.CreateNonMidnightTimeOfDay());

        // Act
        var selected = CatalogueMatchScorer.SelectBestMatch(
            probe,
            [sameDayWrongAudio, correctAudio],
            youTubePublished: probe.ReleaseUtc);

        // Assert
        selected.Should().BeSameAs(correctAudio);
    }

    [Theory(DisplayName =
        "In CatalogueMatchScorer.SelectBestMatch, when an identical-title candidate exists in the show, " +
        "a zero-title-evidence candidate must not win even if the identical-title candidate sits outside the " +
        "release window, on both Spotify and Apple.")]
    [MemberData(nameof(AudioPlatforms))]
    public void scorer_rejects_zero_title_candidate_when_identical_title_candidate_exists_in_show(
        bool isSpotify)
    {
        // Arrange
        var baseTitle = _fixture.CreateShortTitle();
        var wrongTitle = _fixture.CreateTitleWithNoCatalogueTitleEvidenceAgainst(baseTitle);
        var probeLength = CreateBaseDuration();
        var probeDesc = CreateLowercaseDescription(SharedProperNounA);
        var wrongDesc = CreateDivergentLowercaseDescription(probeDesc, SharedProperNounA);
        var probe = CreateYouTubeProbe(
            baseTitle.ToUpperInvariant(),
            probeDesc,
            probeLength);
        var sameDayWrongAudio = CreateAudioCandidate(
            isSpotify,
            wrongTitle,
            wrongDesc,
            probeLength + WrongAudioDelta,
            dayOffset: -3,
            appleTimeOfDay: _fixture.CreateNonMidnightTimeOfDay());
        var identicalTitleOutsideWindow = CreateAudioCandidate(
            isSpotify,
            baseTitle,
            CreateDivergentLowercaseDescription(probeDesc),
            probeLength + CorrectAudioDelta,
            dayOffset: 0,
            appleTimeOfDay: CorrectAppleTimeOfDay);

        // Act
        var outsideWindowScore = CatalogueMatchScorer.Score(
            probe, identicalTitleOutsideWindow, youTubePublished: probe.ReleaseUtc);
        var wrongAloneMeetsThreshold = CatalogueMatchScorer.MeetsMatchThreshold(
            probe, sameDayWrongAudio, youTubePublished: probe.ReleaseUtc);
        var selected = CatalogueMatchScorer.SelectBestMatch(
            probe,
            [sameDayWrongAudio, identicalTitleOutsideWindow],
            youTubePublished: probe.ReleaseUtc);

        // Assert
        outsideWindowScore.Should().Be(0, "identical-title row sits outside the release window and shares no description match");
        wrongAloneMeetsThreshold.Should().BeTrue(
            "same-day in-band duration plus shared proper noun meets threshold on its own");
        selected.Should().BeNull();
    }

    [Theory(DisplayName =
        "In CatalogueMatchScorer.SelectBestMatch, an exact title outranks a fuzzy title variant when duration " +
        "and release are identical, because exact title matches score equal to fuzzy and win the tie-break.")]
    [MemberData(nameof(AudioPlatforms))]
    public void scorer_ranks_exact_title_above_fuzzy_title_variant(bool isSpotify)
    {
        // Arrange
        var baseTitle = _fixture.CreateShortTitle();
        var fuzzyTitle = DomainTestFixture.CreateFuzzyTitleVariant(
            baseTitle, FuzzyTitleVariantStrategy.ReplaceWord);
        var probeLength = CreateBaseDuration();
        var probe = CreateYouTubeProbe(baseTitle, string.Empty, probeLength);
        var sharedAppleTime = _fixture.CreateNonMidnightTimeOfDay();
        var fuzzyCandidate = CreateAudioCandidate(
            isSpotify,
            fuzzyTitle,
            string.Empty,
            probeLength + CorrectAudioDelta,
            dayOffset: -3,
            appleTimeOfDay: sharedAppleTime);
        var exactCandidate = CreateAudioCandidate(
            isSpotify,
            baseTitle,
            string.Empty,
            probeLength + CorrectAudioDelta,
            dayOffset: -3,
            appleTimeOfDay: sharedAppleTime);

        var exactScore = CatalogueMatchScorer.Score(probe, exactCandidate, youTubePublished: probe.ReleaseUtc);
        var fuzzyScore = CatalogueMatchScorer.Score(probe, fuzzyCandidate, youTubePublished: probe.ReleaseUtc);
        fuzzyScore.Should().BeGreaterThanOrEqualTo(
            CatalogueMatchScorer.MatchThreshold,
            "fuzzy variant must clear the match threshold to compete");

        // Act
        var selected = CatalogueMatchScorer.SelectBestMatch(
            probe,
            [fuzzyCandidate, exactCandidate],
            youTubePublished: probe.ReleaseUtc);

        // Assert
        exactScore.Should().Be(fuzzyScore);
        selected.Should().BeSameAs(exactCandidate);
    }

    [Theory(DisplayName =
        "When a catalogue parent with same-day-only title matching (#1161) encounters a reused exact title on " +
        "the previous day with out-of-band duration and one shared proper noun, the score stays below threshold " +
        "and does not attach, on both Spotify and Apple.")]
    [MemberData(nameof(AudioPlatforms))]
    public void reused_exact_title_on_adjacent_day_with_out_of_band_duration_and_one_proper_noun_does_not_attach(
        bool isSpotify)
    {
        // Arrange
        var reusedTitle = _fixture.CreateShortTitle();
        var probeLength = CreateBaseDuration();
        var outOfBandLength = probeLength + CatalogueMatchScorer.GetDurationBand(probeLength, probeLength) + TimeSpan.FromMinutes(10);
        var probeDesc = CreateLowercaseDescription(SharedProperNounA);
        var previousDayDesc = CreateDivergentLowercaseDescription(probeDesc, SharedProperNounA);
        var probe = CreateYouTubeProbe(reusedTitle, probeDesc, probeLength);
        var previousDayAudio = CreateAudioCandidate(
            isSpotify,
            reusedTitle,
            previousDayDesc,
            outOfBandLength,
            dayOffset: -4,
            appleTimeOfDay: WrongAppleTimeOfDay);
        var podcast = _fixture.CreatePodcast(p => p.CatalogueParentSameTitleMatching = true);

        // Act
        var score = CatalogueMatchScorer.Score(probe, previousDayAudio, youTubePublished: probe.ReleaseUtc);
        var matched = _matcher.FindCatalogueMatchByLength(
            probe,
            [previousDayAudio],
            podcast,
            episodeMatchRegex: null,
            new CatalogueMatchByLengthOptions(
                EnrichingYouTubeDiscoveredEpisode: true,
                YouTubePublished: probe.ReleaseUtc));

        // Assert
        score.Should().Be(
            CatalogueMatchScorer.ExactTitlePoints +
            CatalogueMatchScorer.WeakInWindowReleasePoints +
            CatalogueMatchScorer.SingleSharedProperNounPoints);
        score.Should().BeLessThan(CatalogueMatchScorer.MatchThreshold);
        matched.Should().BeNull();
    }

    [Fact(DisplayName =
        "When enriching a YouTube-discovered episode with an uppercase title, SelectReleaseAlignedTitleMatch " +
        "prefers a day-aligned mixed-case exact title over a closer-release containing title, because exact-title " +
        "preference is case-insensitive.")]
    public void select_release_aligned_title_match_prefers_case_insensitive_exact_over_closer_containing_title()
    {
        // Arrange
        var baseTitle = _fixture.CreateShortTitle();
        var probeLength = CreateBaseDuration();
        var probeRelease = DomainTestFixture.UtcAtTime(-2, _fixture.CreateNonMidnightTimeOfDay());
        var probe = _fixture.CreateEpisode(e =>
        {
            e.Title = baseTitle.ToUpperInvariant();
            e.Length = probeLength;
            e.ReleaseUtc = probeRelease;
            e.YouTubeId = _fixture.CreateYouTubeId();
        });
        var closerContaining = _fixture.CreateEpisode(e =>
        {
            e.Title = $"{baseTitle} extended edition";
            e.Length = probeLength;
            e.ReleaseUtc = probeRelease.AddMinutes(10);
            e.AppleId = _fixture.CreateAppleId();
        });
        var exactMixedCase = _fixture.CreateEpisode(e =>
        {
            e.Title = baseTitle;
            e.Length = probeLength;
            e.ReleaseUtc = probeRelease.AddHours(2);
            e.AppleId = _fixture.CreateAppleId();
        });
        var podcast = _fixture.CreatePodcast();

        // Act
        var matched = _matcher.FindCatalogueMatchByLength(
            probe,
            [closerContaining, exactMixedCase],
            podcast,
            episodeMatchRegex: null,
            new CatalogueMatchByLengthOptions(
                EnrichingYouTubeDiscoveredEpisode: true,
                YouTubePublished: probe.ReleaseUtc));

        // Assert
        matched.Should().BeSameAs(exactMixedCase);
    }

    [Fact(DisplayName =
        "Equals-or-contains title match is case-insensitive ordinal so an uppercase YouTube title " +
        "matches its mixed-case audio counterpart on both exact and substring comparisons.")]
    public void equals_or_contains_matches_uppercase_against_mixed_case_titles()
    {
        // Arrange
        var mixedCase = _fixture.CreateShortTitle();
        var uppercase = mixedCase.ToUpperInvariant();
        var longerMixedCase = $"{mixedCase} extended edition";

        // Act
        var exactDifferentCase = EpisodeTitleMatch.EqualsOrContains(mixedCase, uppercase);
        var substringDifferentCase = EpisodeTitleMatch.EqualsOrContains(longerMixedCase, uppercase);

        // Assert
        exactDifferentCase.Should().BeTrue();
        substringDifferentCase.Should().BeTrue();
    }

    private TimeSpan CreateBaseDuration() => _fixture.CreateDuration() + TimeSpan.FromMinutes(5);

    private string CreateLowercaseDescription(params string[] properNouns)
    {
        var filler = $"{_fixture.CreateShortTitle().ToLowerInvariant()} {_fixture.CreateShortTitle().ToLowerInvariant()}";
        return properNouns.Length == 0
            ? filler
            : $"{filler} {string.Join(" and ", properNouns)} {_fixture.CreateShortTitle().ToLowerInvariant()}.";
    }

    private string CreateDivergentLowercaseDescription(string otherDescription, params string[] properNouns)
    {
        var release = DomainTestFixture.UtcDateDaysAgo(2);
        var probe = _fixture.CreateEpisode(e =>
        {
            e.Title = string.Empty;
            e.Description = otherDescription;
            e.Length = TimeSpan.Zero;
            e.ReleaseUtc = release;
            e.Subjects = [];
            e.Guests = [];
        });
        var spotifyId = _fixture.CreateSpotifyId();
        for (var attempt = 0; attempt < 200; attempt++)
        {
            var candidate = CreateLowercaseDescription(properNouns);
            var item = _fixture.CreateEpisode(e =>
            {
                e.Title = string.Empty;
                e.Description = candidate;
                e.Length = TimeSpan.Zero;
                e.ReleaseUtc = release;
                e.SpotifyId = spotifyId;
                e.Subjects = [];
                e.Guests = [];
            });
            if (CatalogueMatchScorer.Score(probe, item) == 0)
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("Could not generate a non-fuzzy-matching lowercase description.");
    }

    private Episode CreateYouTubeProbe(string title, string description, TimeSpan length) =>
        _fixture.CreateEpisode(e =>
        {
            e.Title = title;
            e.Description = description;
            e.Length = length;
            e.ReleaseUtc = DomainTestFixture.UtcAtTime(-3, ProbeTimeOfDay);
            e.YouTubeId = _fixture.CreateYouTubeId();
            e.Subjects = [];
            e.Guests = [];
        });

    private Episode CreateAudioCandidate(
        bool isSpotify,
        string title,
        string description,
        TimeSpan length,
        int dayOffset,
        TimeSpan appleTimeOfDay) =>
        _fixture.CreateEpisode(e =>
        {
            e.Title = title;
            e.Description = description;
            e.Length = length;
            e.ReleaseUtc = isSpotify
                ? DomainTestFixture.UtcDateDaysAgo(-dayOffset)
                : DomainTestFixture.UtcAtTime(dayOffset, appleTimeOfDay);
            if (isSpotify)
            {
                e.SpotifyId = _fixture.CreateSpotifyId();
            }
            else
            {
                e.AppleId = _fixture.CreateAppleId();
            }

            e.Subjects = [];
            e.Guests = [];
        });
}
