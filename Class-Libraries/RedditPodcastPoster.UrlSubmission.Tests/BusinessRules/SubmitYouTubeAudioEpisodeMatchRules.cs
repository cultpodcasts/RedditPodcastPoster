using FluentAssertions;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.Matching;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Text.Matchers;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Matching;
using RedditPodcastPoster.UrlSubmission.Models;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules;

/// <summary>
/// #1445: submitting a Spotify URL to an existing podcast must enrich the stored YouTube episode
/// when the two platforms carry a lightly edited title but agree on release (16 seconds apart)
/// and duration (5621s vs 5620s).
/// </summary>
public class SubmitYouTubeAudioEpisodeMatchRules
{
    // Regression baseline: the exact platform titles from #1445. The rule depends on how these two
    // strings score, so they are kept verbatim rather than generated.
    private const string YouTubeTitle =
        "Celebrity exorcist who gave UNQUALIFIED \"medical advice\" SILENCED by bishop for ONE YEAR (pt.II)";

    private const string AudioTitle =
        "Celebrity exorcist who gave BAD medical \"advice\" PUBLICLY SILENCED by bishop for ONE YEAR (pt.II)";

    private static readonly TimeSpan YouTubeLength = TimeSpan.FromSeconds(5621);
    private static readonly TimeSpan AudioLength = TimeSpan.FromSeconds(5620);
    private static readonly TimeSpan YouTubeLagBehindAudio = TimeSpan.FromSeconds(16);

    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly Podcast _podcast;
    private readonly DateTime _audioRelease;

    public SubmitYouTubeAudioEpisodeMatchRules()
    {
        _podcast = _fixture.CreatePodcast();
        _audioRelease = DomainTestFixture.UtcAtTime(-1, TimeSpan.FromHours(15));
    }

    private IEpisodeHelper Sut => _mocker.CreateInstance<EpisodeHelper>();

    [Fact(DisplayName =
        "When a Spotify URL is submitted and the stored YouTube-only episode has a lightly edited title, " +
        "a release 16 seconds later and the same duration, it matches, because release and duration " +
        "corroborate a title that scores below the title-only bar.")]
    public void spotify_submit_matches_youtube_episode_with_edited_title_same_release_and_duration()
    {
        // Arrange
        var stored = StoredYouTubeEpisode(_audioRelease.Add(YouTubeLagBehindAudio), YouTubeLength);
        var item = SpotifySubmit(AudioTitle, _audioRelease, AudioLength);
        var titleScore = FuzzyMatcher.Score(AudioTitle, YouTubeTitle);

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        titleScore.Should().BeInRange(EpisodeHelper.MinCrossPlatformFuzzyTitleMatch, 94,
            "the edited titles must sit between the cross-platform bar and the title-only bar of 95");
        result.Should().BeTrue();
    }

    [Fact(DisplayName =
        "When the Spotify release is date-only (midnight UTC) on the YouTube publish day, the edited-title pair " +
        "still matches, because the Spotify catalogue carries no time of day and the same calendar day is enough.")]
    public void spotify_submit_with_date_only_release_matches_youtube_episode_on_same_day()
    {
        // Arrange
        var stored = StoredYouTubeEpisode(_audioRelease.Add(YouTubeLagBehindAudio), YouTubeLength);
        var item = SpotifySubmit(AudioTitle, _audioRelease.Date, AudioLength);

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        result.Should().BeTrue();
    }

    [Fact(DisplayName =
        "When a YouTube URL is submitted and the stored Spotify-only episode has the lightly edited title " +
        "on the same release and duration, it matches, because the YouTube↔audio rule is symmetric.")]
    public void youtube_submit_matches_spotify_episode_with_edited_title_same_release_and_duration()
    {
        // Arrange
        var stored = _fixture.CreateStoredEpisodeWithSpotifyOnly(_podcast, _audioRelease, AudioLength, AudioTitle);
        var youTubeId = _fixture.CreateYouTubeId();
        var youTube = new CategorisedYouTubeItem(
            _fixture.CreateYouTubeChannelId(), youTubeId, _podcast.Name, string.Empty, string.Empty,
            YouTubeTitle, string.Empty, _audioRelease.Add(YouTubeLagBehindAudio), YouTubeLength,
            _fixture.DefaultYouTubeUrl(youTubeId), false, null, null);
        var item = new CategorisedItem(_podcast, [stored], null, null, null, youTube, null, Service.YouTube);

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        result.Should().BeTrue();
    }

    [Fact(DisplayName =
        "When the edited titles share a calendar day but the durations differ by more than the cross-platform " +
        "band, the stored YouTube episode does not match, because a similar title alone is not enough.")]
    public void spotify_submit_does_not_match_when_duration_is_outside_cross_platform_band()
    {
        // Arrange
        var stored = StoredYouTubeEpisode(_audioRelease.Add(YouTubeLagBehindAudio), YouTubeLength);
        var item = SpotifySubmit(
            AudioTitle,
            _audioRelease,
            YouTubeLength - EpisodeHelper.CrossPlatformDurationTolerance(YouTubeLength, YouTubeLength) -
            TimeSpan.FromSeconds(1));

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        result.Should().BeFalse();
    }

    [Fact(DisplayName =
        "When the edited titles and duration agree but the Spotify release is days away from the YouTube publish, " +
        "the stored episode does not match, because a recycled title on another day must not attach.")]
    public void spotify_submit_does_not_match_when_release_is_on_a_different_day()
    {
        // Arrange
        var stored = StoredYouTubeEpisode(_audioRelease.Add(YouTubeLagBehindAudio), YouTubeLength);
        var item = SpotifySubmit(AudioTitle, _audioRelease.AddDays(3), AudioLength);

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        result.Should().BeFalse();
    }

    [Fact(DisplayName =
        "When release and duration agree but the stored title is unrelated, the stored episode does not match, " +
        "because release and duration alone do not identify an episode on submit.")]
    public void spotify_submit_does_not_match_unrelated_title_on_same_release_and_duration()
    {
        // Arrange
        var unrelatedTitle = _fixture.CreateTitleNotContainedIn(AudioTitle);
        var stored = _fixture.CreateStoredEpisodeWithYouTubeOnly(
            _podcast, _audioRelease.Add(YouTubeLagBehindAudio), YouTubeLength, unrelatedTitle);
        var item = SpotifySubmit(AudioTitle, _audioRelease, AudioLength);

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        FuzzyMatcher.Score(AudioTitle, unrelatedTitle).Should().BeLessThan(EpisodeHelper.MinCrossPlatformFuzzyTitleMatch);
        result.Should().BeFalse();
    }

    [Fact(DisplayName =
        "When the stored episode already carries a different Spotify id, the edited-title pair does not match, " +
        "because a conflicting identity is not silently overwritten on submit.")]
    public void spotify_submit_does_not_match_episode_with_conflicting_spotify_id()
    {
        // Arrange
        var stored = StoredYouTubeEpisode(_audioRelease.Add(YouTubeLagBehindAudio), YouTubeLength);
        EpisodeServicePresence.SetSpotifyIdentity(stored, _fixture.CreateSpotifyId());
        var item = SpotifySubmit(AudioTitle, _audioRelease, AudioLength);

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        result.Should().BeFalse();
    }

    [Fact(DisplayName =
        "When a secondary Apple id resolved for a Spotify submit is already on a different stored episode " +
        "with an unrelated title, an earlier release and a different duration, that episode does not match, " +
        "because a secondary id hit must still look like the submitted episode.")]
    public void secondary_apple_id_on_unrelated_episode_does_not_match()
    {
        // Arrange
        var appleId = _fixture.CreateAppleId();
        var unrelatedTitle = _fixture.CreateTitleNotContainedIn(AudioTitle);
        var wrong = _fixture.BuildEpisode()
            .WithPodcast(_podcast)
            .WithTitle(unrelatedTitle)
            .WithRelease(_audioRelease.AddHours(-37))
            .WithLength(AudioLength + TimeSpan.FromMinutes(13))
            .WithYouTube(_fixture.CreateYouTubeId())
            .WithSpotify(_fixture.CreateSpotifyId())
            .WithApple(appleId)
            .Create();
        var item = SpotifySubmit(AudioTitle, _audioRelease, AudioLength) with
        {
            ResolvedAppleItem = AppleItem(appleId)
        };

        // Act
        var result = Sut.IsMatchingEpisode(wrong, item);

        // Assert
        result.Should().BeFalse();
    }

    [Fact(DisplayName =
        "When a secondary Apple id resolved for a Spotify submit is on the stored episode that matches the " +
        "submitted release, duration and edited title, it still matches, because the sanity check only " +
        "rejects implausible hits.")]
    public void secondary_apple_id_on_matching_episode_still_matches()
    {
        // Arrange
        var appleId = _fixture.CreateAppleId();
        var stored = StoredYouTubeEpisode(_audioRelease.Add(YouTubeLagBehindAudio), YouTubeLength);
        EpisodeServicePresence.SetAppleIdentity(stored, appleId);
        var item = SpotifySubmit(AudioTitle, _audioRelease, AudioLength) with
        {
            ResolvedAppleItem = AppleItem(appleId)
        };

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        result.Should().BeTrue();
    }

    [Fact(DisplayName =
        "When the durations differ by just under the YouTube↔audio band (the greater of 2 minutes or 3%), " +
        "the edited-title pair still matches, because the band is inclusive of near-identical lengths.")]
    public void spotify_submit_matches_when_duration_is_just_inside_cross_platform_band()
    {
        // Arrange
        var band = EpisodeHelper.CrossPlatformDurationTolerance(YouTubeLength, YouTubeLength);
        var stored = StoredYouTubeEpisode(_audioRelease.Add(YouTubeLagBehindAudio), YouTubeLength);
        var item = SpotifySubmit(AudioTitle, _audioRelease, YouTubeLength - band + TimeSpan.FromSeconds(1));

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        band.Should().BeLessThan(TimeSpan.FromMinutes(5), "the band is tighter than the generic cross-platform band");
        result.Should().BeTrue();
    }

    [Fact(DisplayName =
        "When the stored YouTube episode is part I and the submitted Spotify episode is part II of the same " +
        "story on the same day with a similar duration, it does not match, because differing part numbers " +
        "mark different episodes however close the titles score.")]
    public void spotify_submit_part_two_does_not_match_youtube_part_one_on_same_day()
    {
        // Arrange
        var partOneTitle = YouTubeTitle.Replace("(pt.II)", "(pt.I)");
        var stored = _fixture.CreateStoredEpisodeWithYouTubeOnly(
            _podcast, _audioRelease.Add(YouTubeLagBehindAudio), YouTubeLength - TimeSpan.FromSeconds(60),
            partOneTitle);
        var item = SpotifySubmit(AudioTitle, _audioRelease, AudioLength);

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        FuzzyMatcher.Score(AudioTitle, partOneTitle)
            .Should().BeGreaterThanOrEqualTo(EpisodeHelper.MinCrossPlatformFuzzyTitleMatch,
                "the part marker, not the fuzzy score, is what must block this pair");
        result.Should().BeFalse();
    }

    [Fact(DisplayName =
        "When a submitted title differs from a stored title only by its part number, the title-only path " +
        "does not match, because part 1 and part 2 of a story are different episodes even at a 95+ score.")]
    public void title_only_path_does_not_match_differing_part_numbers()
    {
        // Arrange
        var stem = _fixture.CreateLongTitle();
        var storedTitle = stem + " (part 1)";
        var submittedTitle = stem + " (part 2)";
        var stored = _fixture.CreateStoredEpisodeWithYouTubeOnly(
            _podcast, _audioRelease.AddDays(-10), YouTubeLength, storedTitle);
        var item = SpotifySubmit(submittedTitle, _audioRelease, AudioLength);

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        FuzzyMatcher.Score(submittedTitle, storedTitle).Should().BeGreaterThanOrEqualTo(95,
            "the titles must clear the title-only bar so the part guard is what blocks them");
        result.Should().BeFalse();
    }

    [Fact(DisplayName =
        "When a stored title is contained in the submitted title but the part numbers differ (pt 1 vs pt 10), " +
        "the stored episode does not match, because containment must not cross part numbers.")]
    public void contains_path_does_not_match_differing_part_numbers()
    {
        // Arrange
        var stem = _fixture.CreateTitle();
        var storedTitle = stem + " pt 1";
        var submittedTitle = stem + " pt 10";
        var stored = _fixture.CreateStoredEpisodeWithYouTubeOnly(
            _podcast, _audioRelease.AddDays(-10), YouTubeLength, storedTitle);
        var item = SpotifySubmit(submittedTitle, _audioRelease, AudioLength);

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        submittedTitle.Should().Contain(storedTitle);
        result.Should().BeFalse();
    }

    [Fact(DisplayName =
        "When the submitted title only adds a year suffix to the stored title (Part 2 (2024) vs Part 2), " +
        "the stored episode still matches, because a year is not a part number.")]
    public void year_suffix_does_not_block_contains_match()
    {
        // Arrange
        var stem = _fixture.CreateTitle();
        var storedTitle = stem + " Part 2";
        var submittedTitle = storedTitle + " (2024)";
        var stored = _fixture.CreateStoredEpisodeWithYouTubeOnly(
            _podcast, _audioRelease.AddDays(-10), YouTubeLength, storedTitle);
        var item = SpotifySubmit(submittedTitle, _audioRelease, AudioLength);

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        EpisodeTitlePartMarkers.Conflict(submittedTitle, storedTitle).Should().BeFalse();
        result.Should().BeTrue();
    }

    [Fact(DisplayName =
        "When a secondary Apple id resolved for a Spotify submit is on a stored episode with an unrelated title " +
        "but the same day and the same duration, that episode does not match, because a secondary id hit " +
        "needs title evidence and release and duration alone are not enough.")]
    public void secondary_apple_id_on_unrelated_title_same_day_same_duration_does_not_match()
    {
        // Arrange
        var appleId = _fixture.CreateAppleId();
        var unrelatedTitle = _fixture.CreateTitleNotContainedIn(AudioTitle);
        var sibling = _fixture.CreateStoredEpisodeWithYouTubeOnly(
            _podcast, _audioRelease.Add(YouTubeLagBehindAudio), AudioLength, unrelatedTitle);
        EpisodeServicePresence.SetAppleIdentity(sibling, appleId);
        var item = SpotifySubmit(AudioTitle, _audioRelease, AudioLength) with
        {
            ResolvedAppleItem = AppleItem(appleId)
        };

        // Act
        var result = Sut.IsMatchingEpisode(sibling, item);

        // Assert
        FuzzyMatcher.Score(AudioTitle, unrelatedTitle).Should().BeLessThan(EpisodeHelper.MinCrossPlatformFuzzyTitleMatch);
        result.Should().BeFalse();
    }

    [Fact(DisplayName =
        "When Apple submit MatchOtherServices returns the YouTube id already on the only episode of a podcast " +
        "that has no Apple show id and no Spotify show id, and the titles agree, IsMatchingEpisode is true so " +
        "submit enriches that YouTube episode instead of creating another (#1608).")]
    public void apple_submit_to_podcast_without_show_ids_matches_its_youtube_episode()
    {
        // Arrange
        var stored = StoredYouTubeEpisode(_audioRelease.Add(YouTubeLagBehindAudio), YouTubeLength);
        var youTubeId = EpisodeServicePresence.YouTubeEpisodeId(stored)!;
        var appleId = _fixture.CreateAppleId();
        var item = new CategorisedItem(
            _podcast, [stored], null, null, AppleItem(appleId),
            YouTubeItem(youTubeId, YouTubeTitle, _audioRelease.Add(YouTubeLagBehindAudio), YouTubeLength),
            null, Service.Apple);

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        _podcast.AppleId.Should().BeNull();
        _podcast.SpotifyId.Should().BeNullOrEmpty();
        result.Should().BeTrue();
    }

    [Fact(DisplayName =
        "When Spotify submit MatchOtherServices returns the YouTube id already on the only episode of a podcast " +
        "that has no Apple show id and no Spotify show id, and the titles agree, IsMatchingEpisode is true so " +
        "submit enriches that YouTube episode instead of creating another (#1608).")]
    public void spotify_submit_to_podcast_without_show_ids_matches_its_youtube_episode()
    {
        // Arrange
        var stored = StoredYouTubeEpisode(_audioRelease.Add(YouTubeLagBehindAudio), YouTubeLength);
        var youTubeId = EpisodeServicePresence.YouTubeEpisodeId(stored)!;
        var item = SpotifySubmit(AudioTitle, _audioRelease, AudioLength) with
        {
            ResolvedYouTubeItem = YouTubeItem(youTubeId, YouTubeTitle, _audioRelease.Add(YouTubeLagBehindAudio),
                YouTubeLength)
        };

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        _podcast.AppleId.Should().BeNull();
        _podcast.SpotifyId.Should().BeNullOrEmpty();
        result.Should().BeTrue();
    }

    // #1637 prod pair: Discovery YouTube live title vs Spotify show-notes title. Kept verbatim so the
    // fuzzy score below the cross-platform bar stays the regression signal.
    private const string StrategySessionsYouTubeTitle =
        "Cult Marketing with Dr Mara Einstein | Strategy Sessions Podcast Live";

    private const string StrategySessionsSpotifyTitle =
        "Cult Marketing (Part 1) – Do Marketers Use The Same Tactics As Cults? With Dr Mara Einstein";

    [Fact(DisplayName =
        "When Spotify submit MatchOtherServices returns the YouTube id already on a YouTube-only episode, " +
        "release and duration agree, but the Spotify show-notes title and YouTube live title score below the " +
        "cross-platform fuzzy bar, IsMatchingEpisode is still true, because exact YouTube ownership must enrich " +
        "that holder instead of CreateNew stamping the same YouTube id onto a duplicate (#1637).")]
    public void spotify_submit_with_divergent_titles_still_matches_youtube_holder_by_secondary_id()
    {
        // Arrange
        var youTubeRelease = _audioRelease.Add(YouTubeLagBehindAudio);
        var stored = _fixture.CreateStoredEpisodeWithYouTubeOnly(
            _podcast, youTubeRelease, YouTubeLength, StrategySessionsYouTubeTitle);
        var youTubeId = EpisodeServicePresence.YouTubeEpisodeId(stored)!;
        var item = SpotifySubmit(StrategySessionsSpotifyTitle, _audioRelease, AudioLength) with
        {
            ResolvedYouTubeItem = YouTubeItem(
                youTubeId, StrategySessionsYouTubeTitle, youTubeRelease, YouTubeLength)
        };
        var titleScore = FuzzyMatcher.Score(StrategySessionsSpotifyTitle, StrategySessionsYouTubeTitle);

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        titleScore.Should().BeLessThan(EpisodeHelper.MinCrossPlatformFuzzyTitleMatch,
            "the prod titles must stay below the title-evidence bar so this path is the exact YouTube-id rule");
        result.Should().BeTrue();
    }

    [Fact(DisplayName =
        "When Spotify submit MatchOtherServices returns the YouTube id already on a YouTube-only Part 2 sibling, " +
        "release and duration agree, but the Spotify title is Part 1, IsMatchingEpisode is false, because conflicting " +
        "part markers must reject exact-YouTube-id enrichment of the wrong multi-part holder (#1637 / #1445).")]
    public void spotify_part_one_does_not_enrich_part_two_youtube_holder_by_secondary_id()
    {
        // Arrange
        var stem = _fixture.CreateTitle();
        var spotifyTitle = $"{stem} (Part 1)";
        var youTubeTitle = $"{stem} (Part 2)";
        var youTubeRelease = _audioRelease.Add(YouTubeLagBehindAudio);
        var stored = _fixture.CreateStoredEpisodeWithYouTubeOnly(
            _podcast, youTubeRelease, YouTubeLength, youTubeTitle);
        var youTubeId = EpisodeServicePresence.YouTubeEpisodeId(stored)!;
        var item = SpotifySubmit(spotifyTitle, _audioRelease, AudioLength) with
        {
            ResolvedYouTubeItem = YouTubeItem(youTubeId, youTubeTitle, youTubeRelease, YouTubeLength)
        };

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        EpisodeTitlePartMarkers.Conflict(spotifyTitle, youTubeTitle).Should().BeTrue();
        result.Should().BeFalse();
    }

    // #2337 prod pair: the audio title and the retitled YouTube upload. Kept verbatim so the fuzzy score below the
    // cross-platform bar stays the regression signal.
    private const string InterviewSpotifyTitle =
        "Andrew Lownie: Why Andrew May Never Have His Day in Court | New Year's Eve Special";

    private const string InterviewYouTubeTitle =
        "Royal Secrets: Andrew in Court Would Be \"the End of the Monarchy\" | Andrew Lownie";

    private static readonly TimeSpan InterviewAudioLength = TimeSpan.FromSeconds(2875.742);
    private static readonly TimeSpan InterviewVideoLength = TimeSpan.FromSeconds(2876);
    private static readonly TimeSpan InterviewVideoLag = TimeSpan.FromSeconds(12);

    [Fact(DisplayName =
        "When a YouTube URL is submitted and the lookup returns a Spotify or Apple id already on a stored audio " +
        "episode with a different title, it matches if no id disagrees, the release day agrees, the lengths are " +
        "within 5 seconds and no other stored episode also fits (#2337).")]
    public void youtube_submit_matches_retitled_audio_episode_by_secondary_ids()
    {
        // Arrange
        var (stored, item) = RetitledYouTubeSubmit(InterviewSpotifyTitle, InterviewYouTubeTitle, InterviewVideoLength);

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        FuzzyMatcher.Score(InterviewYouTubeTitle, InterviewSpotifyTitle)
            .Should().BeLessThan(EpisodeHelper.MinCrossPlatformFuzzyTitleMatch);
        result.Should().BeTrue();
    }

    [Fact(DisplayName =
        "When the secondary ids match a retitled stored audio episode but the titles carry conflicting part " +
        "numbers, it does not match, because different parts are different episodes (#2337).")]
    public void youtube_submit_does_not_match_conflicting_parts_by_secondary_ids()
    {
        // Arrange
        var (stored, item) = RetitledYouTubeSubmit(
            InterviewSpotifyTitle + " (Part 1)", InterviewYouTubeTitle + " (Part 2)", InterviewVideoLength);

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        result.Should().BeFalse();
    }

    [Fact(DisplayName =
        "When the secondary ids match a retitled stored audio episode but the durations differ by more than a few " +
        "seconds, it does not match, because without title evidence only a near-identical length will do (#2337).")]
    public void youtube_submit_does_not_match_by_secondary_ids_outside_the_tight_duration_bound()
    {
        // Arrange
        var (stored, item) = RetitledYouTubeSubmit(
            InterviewSpotifyTitle, InterviewYouTubeTitle,
            InterviewAudioLength + EpisodeHelper.SecondaryIdOnlyDurationTolerance + TimeSpan.FromSeconds(1));

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        result.Should().BeFalse();
    }

    [Fact(DisplayName =
        "When the secondary ids match a stored audio episode that already holds a different YouTube id, it does " +
        "not match, because a stored YouTube identity is not overwritten on submit (#2337).")]
    public void youtube_submit_does_not_match_episode_with_another_youtube_id()
    {
        // Arrange
        var (stored, item) = RetitledYouTubeSubmit(InterviewSpotifyTitle, InterviewYouTubeTitle, InterviewVideoLength);
        EpisodeServicePresence.SetYouTubeIdentity(stored, _fixture.CreateYouTubeId());

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        result.Should().BeFalse();
    }

    [Theory(DisplayName =
        "When one of the resolved Spotify and Apple ids matches a retitled stored audio episode but the other " +
        "differs from its stored id, it does not match, because the two lookups disagree (#2337).")]
    [InlineData(true)]
    [InlineData(false)]
    public void youtube_submit_does_not_match_when_an_audio_id_disagrees(bool appleDiffers)
    {
        // Arrange
        var (stored, item) = RetitledYouTubeSubmit(InterviewSpotifyTitle, InterviewYouTubeTitle, InterviewVideoLength);
        if (appleDiffers)
        {
            EpisodeServicePresence.SetAppleIdentity(stored, _fixture.CreateAppleId());
        }
        else
        {
            EpisodeServicePresence.SetSpotifyIdentity(stored, _fixture.CreateSpotifyId());
        }

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        result.Should().BeFalse();
    }

    [Fact(DisplayName =
        "When another stored episode of the podcast has the same release day and a length within 5 seconds, the " +
        "id hit on a retitled episode does not match, because release and length cannot tell them apart (#2337).")]
    public void youtube_submit_does_not_match_when_another_episode_also_fits()
    {
        // Arrange
        var (stored, item) = RetitledYouTubeSubmit(InterviewSpotifyTitle, InterviewYouTubeTitle, InterviewVideoLength);
        var sibling = _fixture.CreateStoredEpisodeWithSpotifyOnly(
            _podcast, _audioRelease, InterviewAudioLength, _fixture.CreateTitle());

        // Act
        var result = Sut.IsMatchingEpisode(stored, item with { MatchingPodcastEpisodes = [stored, sibling] });

        // Assert
        result.Should().BeFalse();
    }

    [Fact(DisplayName =
        "When the ids and length match a retitled stored audio episode released on another day, it does not match, " +
        "because the release has to agree (#2337).")]
    public void youtube_submit_does_not_match_by_secondary_ids_on_another_day()
    {
        // Arrange
        var (stored, item) = RetitledYouTubeSubmit(InterviewSpotifyTitle, InterviewYouTubeTitle, InterviewVideoLength);
        stored.ReleaseUtc = _audioRelease.AddDays(-3);

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        result.Should().BeFalse();
    }

    private (Episode Stored, CategorisedItem Item) RetitledYouTubeSubmit(
        string audioTitle, string videoTitle, TimeSpan videoLength)
    {
        var stored = _fixture.CreateStoredEpisodeWithSpotifyOnly(
            _podcast, _audioRelease, InterviewAudioLength, audioTitle);
        var appleId = _fixture.CreateAppleId();
        EpisodeServicePresence.SetAppleIdentity(stored, appleId);
        var spotifyId = EpisodeServicePresence.SpotifyEpisodeId(stored)!;
        var spotify = new CategorisedSpotifyItem(
            _fixture.CreateSpotifyId(), spotifyId, _podcast.Name, string.Empty, string.Empty, audioTitle,
            string.Empty, _audioRelease, InterviewAudioLength, _fixture.DefaultSpotifyUrl(spotifyId), false, null);
        var youTube = YouTubeItem(
            _fixture.CreateYouTubeId(), videoTitle, _audioRelease.Add(InterviewVideoLag), videoLength);
        var item = new CategorisedItem(
            _podcast, [stored], null, spotify, AppleItem(appleId), youTube, null, Service.YouTube);
        return (stored, item);
    }

    private Episode StoredYouTubeEpisode(DateTime release, TimeSpan length) =>
        _fixture.CreateStoredEpisodeWithYouTubeOnly(_podcast, release, length, YouTubeTitle);

    private CategorisedItem SpotifySubmit(string title, DateTime release, TimeSpan duration)
    {
        var spotifyId = _fixture.CreateSpotifyId();
        var spotify = new CategorisedSpotifyItem(
            _fixture.CreateSpotifyId(), spotifyId, _podcast.Name, string.Empty, string.Empty, title,
            string.Empty, release, duration, _fixture.DefaultSpotifyUrl(spotifyId), false, null);
        return new CategorisedItem(_podcast, [], null, spotify, null, null, null, Service.Spotify);
    }

    private CategorisedAppleItem AppleItem(long appleId) =>
        new(_fixture.CreateAppleId(), appleId, _podcast.Name, string.Empty, string.Empty, AudioTitle,
            string.Empty, _audioRelease, AudioLength, _fixture.DefaultAppleUrl(appleId), false, null);

    private CategorisedYouTubeItem YouTubeItem(
        string youTubeId,
        string title,
        DateTime release,
        TimeSpan length) =>
        new(
            _fixture.CreateYouTubeChannelId(), youTubeId, _podcast.Name, string.Empty, string.Empty,
            title, string.Empty, release, length, _fixture.DefaultYouTubeUrl(youTubeId), false, null, null);
}
