using FluentAssertions;
using RedditPodcastPoster.Episodes.Matching;
using RedditPodcastPoster.Episodes.TestSupport;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;

namespace RedditPodcastPoster.Episodes.Tests.BusinessRules.Matching;

/// <summary>
/// #1657 regression rules: a YouTube-first episode whose exact-title audio lands the following day
/// must not lose to an unrelated-title audio row from the previous day, and a zero-title-evidence
/// candidate must not win on in-band duration plus weak release window plus a shared proper noun
/// or when an identical-title candidate exists in the show.
/// </summary>
public class CatalogueExactTitleAndWeakWindowRules
{
    private static readonly TimeSpan ProbeLength = TimeSpan.FromSeconds(2721);
    private static readonly TimeSpan CorrectAudioLength = TimeSpan.FromSeconds(2660);
    private static readonly TimeSpan WrongAudioLength = TimeSpan.FromSeconds(2821);
    private static readonly TimeSpan ProbeTimeOfDay = new(23, 0, 7);
    private static readonly TimeSpan CorrectAppleTimeOfDay = new(22, 3, 40);
    private static readonly TimeSpan WrongAppleTimeOfDay = new(21, 21, 48);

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
        var wrongTitle = _fixture.CreateTitleNotContainedIn(baseTitle);
        var probe = CreateYouTubeProbe(
            baseTitle.ToUpperInvariant(),
            "Investigative update from Marcus Vance and Helena Brooks on the courthouse filing.");
        var correctAudio = CreateAudioCandidate(
            isSpotify,
            baseTitle,
            "Full audio broadcast covering the courthouse filing and witness statements.",
            CorrectAudioLength,
            dayOffset: -2,
            appleTimeOfDay: CorrectAppleTimeOfDay);
        var wrongAudio = CreateAudioCandidate(
            isSpotify,
            wrongTitle,
            "Unrelated fraud coverage featuring Marcus Vance and Helena Brooks in the studio.",
            WrongAudioLength,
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
        var wrongTitle = _fixture.CreateTitleNotContainedIn(probeTitle);
        var probe = CreateYouTubeProbe(
            probeTitle,
            "Investigative report with Marcus Vance covering a courtroom hearing.");
        var wrongAudio = CreateAudioCandidate(
            isSpotify,
            wrongTitle,
            "Completely unrelated story where Marcus Vance discusses a financial scam.",
            WrongAudioLength,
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
        var wrongTitle = _fixture.CreateTitleNotContainedIn(baseTitle);
        var probe = CreateYouTubeProbe(
            baseTitle.ToUpperInvariant(),
            "Special report with Marcus Vance and Helena Brooks on the appellate ruling.");
        var correctAudio = CreateAudioCandidate(
            isSpotify,
            baseTitle,
            "Audio edition of the appellate ruling coverage.",
            CorrectAudioLength,
            dayOffset: -2,
            appleTimeOfDay: CorrectAppleTimeOfDay);
        var sameDayWrongAudio = CreateAudioCandidate(
            isSpotify,
            wrongTitle,
            "Different case discussed by Marcus Vance and Helena Brooks earlier that day.",
            WrongAudioLength,
            dayOffset: -3,
            appleTimeOfDay: new TimeSpan(10, 0, 0));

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
        var wrongTitle = _fixture.CreateTitleNotContainedIn(baseTitle);
        var probe = CreateYouTubeProbe(
            baseTitle.ToUpperInvariant(),
            "Special report with Marcus Vance on the appellate ruling.");
        var sameDayWrongAudio = CreateAudioCandidate(
            isSpotify,
            wrongTitle,
            "Different case discussed by Marcus Vance earlier that day.",
            WrongAudioLength,
            dayOffset: -3,
            appleTimeOfDay: new TimeSpan(10, 0, 0));
        var identicalTitleOutsideWindow = CreateAudioCandidate(
            isSpotify,
            baseTitle,
            "Audio edition of the appellate ruling coverage.",
            CorrectAudioLength,
            dayOffset: 0,
            appleTimeOfDay: CorrectAppleTimeOfDay);

        // Act
        var wrongAloneMeetsThreshold = CatalogueMatchScorer.MeetsMatchThreshold(
            probe, sameDayWrongAudio, youTubePublished: probe.ReleaseUtc);
        var selected = CatalogueMatchScorer.SelectBestMatch(
            probe,
            [sameDayWrongAudio, identicalTitleOutsideWindow],
            youTubePublished: probe.ReleaseUtc);

        // Assert
        wrongAloneMeetsThreshold.Should().BeTrue("same-day in-band duration plus shared proper noun meets threshold on its own");
        selected.Should().BeNull();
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

    private Episode CreateYouTubeProbe(string title, string description) =>
        _fixture.CreateEpisode(e =>
        {
            e.Title = title;
            e.Description = description;
            e.Length = ProbeLength;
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
