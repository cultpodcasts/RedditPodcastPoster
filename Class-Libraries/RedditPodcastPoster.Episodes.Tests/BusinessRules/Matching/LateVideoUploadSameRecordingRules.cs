using FluentAssertions;
using RedditPodcastPoster.Episodes.Matching;
using RedditPodcastPoster.Episodes.TestSupport;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.Episodes.Tests.BusinessRules.Matching;

/// <summary>
/// #2298: a YouTube video uploaded months after the Spotify/Apple release of the same recording (same title, duration
/// within a few seconds) enriches the stored episode and is not added again. The titles need no <c>Episode N</c>
/// marker.
/// </summary>
public class LateVideoUploadSameRecordingRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly IEpisodePlatformMatcher _matcher = EpisodeDomainTestServices.CreatePlatformMatcher();
    private readonly Podcast _podcast;
    private readonly DateTime _audioRelease;
    private readonly DateTime _videoRelease;
    private readonly TimeSpan _length;
    private readonly string _title;

    public LateVideoUploadSameRecordingRules()
    {
        _podcast = _fixture.CreatePodcast();
        _audioRelease = DomainTestFixture.UtcDateDaysAgo(190);
        _videoRelease = DomainTestFixture.UtcAtTime(-1, _fixture.CreateNonMidnightTimeOfDay());
        _length = new TimeSpan(0, 47, 12);
        _title = _fixture.CreateTitle(6);
    }

    private Episode Audio(string title, DateTime? release = null, TimeSpan? length = null) =>
        _fixture.CreateStoredEpisode(_podcast, e =>
        {
            e.Title = title;
            e.Length = length ?? _length;
            e.ReleaseUtc = release ?? _audioRelease;
            EpisodeServicePresence.SetSpotifyIdentity(e, _fixture.CreateSpotifyId());
            EpisodeServicePresence.SetAppleIdentity(e, _fixture.CreateAppleId());
        });

    private Episode Video(string title, TimeSpan? length = null, DateTime? release = null) =>
        _fixture.CreateStoredEpisode(_podcast, e =>
        {
            e.Title = title;
            e.Length = length ?? _length.Add(TimeSpan.FromSeconds(1));
            e.ReleaseUtc = release ?? _videoRelease;
            EpisodeServicePresence.SetYouTubeIdentity(e, _fixture.CreateYouTubeId());
        });

    private EpisodeMatchKind Classify(Episode existing, Episode incoming) =>
        _matcher.Classify(existing, incoming, null, _podcast, [existing]);

    [Theory(DisplayName =
        "A video uploaded months after the audio release, with the same title (case, punctuation and the podcast name " +
        "aside) and a duration within five seconds, is the same recording.")]
    [InlineData("{0}", 0)]
    [InlineData("{0}", 1)]
    [InlineData("{0}", -5)]
    [InlineData("{0} | {1}", 1)]
    public void late_video_is_matched(string videoTitle, int secondsOver)
    {
        // Arrange
        var video = Video(
            string.Format(videoTitle, _title.ToUpperInvariant(), _podcast.Name),
            _length.Add(TimeSpan.FromSeconds(secondsOver)));

        // Act
        var kind = Classify(Audio(_title), video);

        // Assert
        kind.Should().Be(EpisodeMatchKind.LateVideo);
    }

    [Fact(DisplayName =
        "The index merge enriches the stored audio episode with the late video, keeping its release date, instead of " +
        "adding a second episode.")]
    public void merge_enriches_instead_of_adding()
    {
        // Arrange
        var audio = Audio(_title);
        var video = Video(_title);
        var youTubeId = EpisodeServicePresence.YouTubeEpisodeId(video);
        var sut = EpisodeDomainTestServices.CreateMerger();

        // Act
        var result = sut.MergeEpisodes(_podcast, [audio], [video]);

        // Assert
        result.AddedEpisodes.Should().BeEmpty();
        var merged = result.MergedEpisodes.Should().ContainSingle().Which.Existing;
        merged.Id.Should().Be(audio.Id);
        EpisodeServicePresence.YouTubeEpisodeId(merged).Should().Be(youTubeId);
        merged.ReleaseUtc.Should().Be(_audioRelease);
    }

    [Fact(DisplayName =
        "Two stored episodes that both look like the late video add nothing: the merge is reported as ambiguous.")]
    public void two_candidates_add_nothing()
    {
        // Arrange
        var first = Audio(_title);
        var second = Audio(_title, _audioRelease.AddDays(-120));
        var sut = EpisodeDomainTestServices.CreateMerger();

        // Act
        var result = sut.MergeEpisodes(_podcast, [first, second], [Video(_title)]);

        // Assert
        result.AddedEpisodes.Should().BeEmpty();
        result.MergedEpisodes.Should().BeEmpty();
        result.FailedEpisodes.Should().ContainSingle();
    }

    [Theory(DisplayName =
        "A duration more than five seconds apart is not enough to identify a late video: a trailer, a re-edit or " +
        "another episode under the same title is added as before.")]
    [InlineData(6)]
    [InlineData(-90)]
    public void duration_outside_tolerance_is_none(int secondsOver)
    {
        // Arrange
        var video = Video(_title, _length.Add(TimeSpan.FromSeconds(secondsOver)));

        // Act
        var kind = Classify(Audio(_title), video);

        // Assert
        kind.Should().Be(EpisodeMatchKind.None);
    }

    [Theory(DisplayName =
        "A different part, ordinal or season number, or an added word such as trailer or rerun, is a different episode.")]
    [InlineData("{0} Part 1", "{0} Part 2")]
    [InlineData("12. {0}", "13. {0}")]
    [InlineData("{0} Season 1", "{0} Season 2")]
    [InlineData("{0}", "Trailer: {0}")]
    [InlineData("{0}", "{0} (rerun)")]
    public void different_title_is_none(string audioTitle, string videoTitle)
    {
        // Arrange
        var audio = Audio(string.Format(audioTitle, _title));
        var video = Video(string.Format(videoTitle, _title));

        // Act
        var kind = Classify(audio, video);

        // Assert
        kind.Should().Be(EpisodeMatchKind.None);
    }

    [Fact(DisplayName = "A short recurring title of fewer than three words does not identify a late video.")]
    public void short_title_is_none()
    {
        // Arrange
        var title = _fixture.CreateTitle(2);

        // Act
        var kind = Classify(Audio(title), Video(title));

        // Assert
        kind.Should().Be(EpisodeMatchKind.None);
    }

    [Theory(DisplayName =
        "The late-video rule needs the video to be released more than 30 days after the audio.")]
    [InlineData(0, EpisodeMatchKind.None)]
    [InlineData(1, EpisodeMatchKind.LateVideo)]
    public void thirty_day_gap_boundary(int secondsOver, EpisodeMatchKind expected)
    {
        // Arrange
        var video = Video(_title, release: _audioRelease.AddDays(30).AddSeconds(secondsOver));

        // Act
        var kind = Classify(Audio(_title), video);

        // Assert
        kind.Should().Be(expected);
    }

    [Fact(DisplayName =
        "A news organisation or TV show reuses titles, so a late video does not match its stored audio by title.")]
    public void catalogue_parent_is_none()
    {
        // Arrange
        _podcast.CatalogueParentSameTitleMatching = true;

        // Act
        var kind = Classify(Audio(_title), Video(_title));

        // Assert
        kind.Should().Be(EpisodeMatchKind.None);
    }

    [Fact(DisplayName =
        "A release-aligned audio episode wins over an older one of the same title that only matches as a late video.")]
    public void release_aligned_match_wins()
    {
        // Arrange
        var current = Audio(_title, _videoRelease.Date);
        var older = Audio(_title);
        var sut = EpisodeDomainTestServices.CreateMerger();

        // Act
        var result = sut.MergeEpisodes(_podcast, [older, current], [Video(_title)]);

        // Assert
        result.AddedEpisodes.Should().BeEmpty();
        result.MergedEpisodes.Should().ContainSingle().Which.Existing.Id.Should().Be(current.Id);
    }

    [Fact(DisplayName = "A podcast episode-number regex that says the numbers differ overrides the late-video rule.")]
    public void episode_match_regex_difference_wins()
    {
        // Arrange
        var regex = new System.Text.RegularExpressions.Regex(@"^(?<episodematch>\d+)\s");

        // Act
        var kind = _matcher.Classify(
            Audio("12 " + _title), Video("13 " + _title), regex, _podcast, []);

        // Assert
        kind.Should().Be(EpisodeMatchKind.None);
    }
}
