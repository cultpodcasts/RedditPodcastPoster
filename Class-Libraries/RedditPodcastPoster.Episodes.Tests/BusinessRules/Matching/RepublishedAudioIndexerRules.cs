using FluentAssertions;
using RedditPodcastPoster.Episodes.Matching;
using RedditPodcastPoster.Episodes.TestSupport;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.Episodes.Tests.BusinessRules.Matching;

/// <summary>
/// #1889 (Jon, 24 Dec 2026): the indexer recognises Spotify/Apple audio republished long after a stored YouTube-only
/// episode of the same recording, on <see cref="RepublishedAudioMatch"/> evidence, as a heuristic match. Audio is
/// republished only when released more than 30 days after the video (Jon, 25 Dec 2026).
/// </summary>
public class RepublishedAudioIndexerRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly IEpisodePlatformMatcher _matcher = EpisodeDomainTestServices.CreatePlatformMatcher();
    private readonly Podcast _podcast;
    private readonly DateTime _videoRelease;
    private readonly DateTime _republished;
    private readonly TimeSpan _length;

    public RepublishedAudioIndexerRules()
    {
        _podcast = _fixture.CreatePodcast();
        _videoRelease = DomainTestFixture.UtcAtTime(-800, _fixture.CreateNonMidnightTimeOfDay());
        _republished = DomainTestFixture.UtcAtTime(-2, _fixture.CreateNonMidnightTimeOfDay());
        _length = TimeSpan.FromMinutes(25);
    }

    private Episode StoredVideo(string title) =>
        _fixture.CreateStoredEpisode(_podcast, e =>
        {
            e.Title = title;
            e.Length = _length;
            e.ReleaseUtc = _videoRelease;
            EpisodeServicePresence.SetYouTubeIdentity(e, _fixture.CreateYouTubeId());
        });

    private Episode Audio(string title, TimeSpan length, DateTime release, bool apple = false) =>
        _fixture.CreateStoredEpisode(_podcast, e =>
        {
            e.Title = title;
            e.Length = length;
            e.ReleaseUtc = release;
            if (apple)
            {
                EpisodeServicePresence.SetAppleIdentity(e, _fixture.CreateAppleId());
            }
            else
            {
                EpisodeServicePresence.SetSpotifyIdentity(e, _fixture.CreateSpotifyId());
            }
        });

    private EpisodeMatchKind Classify(Episode existing, Episode incoming) =>
        _matcher.Classify(existing, incoming, null, _podcast, [existing]);

    [Theory(DisplayName =
        "Audio published long after a YouTube-only episode, with the same title stem of three or more words (case and " +
        "a leading ordinal ignored) and a tight duration, is a republished-audio match.")]
    [InlineData("48. ", false)]
    [InlineData("48. ", true)]
    [InlineData("", false)]
    public void republished_audio_is_matched(string ordinal, bool apple)
    {
        // Arrange
        var title = _fixture.CreateTitle(6);
        var video = StoredVideo(ordinal + title);

        // Act
        var kind = Classify(video, Audio(title.ToUpperInvariant(), _length.Add(TimeSpan.FromSeconds(-27)), _republished, apple));

        // Assert
        kind.Should().Be(EpisodeMatchKind.RepublishedAudio);
    }

    [Fact(DisplayName =
        "A short recycled title (fewer than three words) does not match republished audio, however close the duration.")]
    public void recycled_short_title_is_none()
    {
        // Arrange
        var title = _fixture.CreateTitle(2);

        // Act
        var kind = Classify(StoredVideo(title), Audio(title.ToUpperInvariant(), _length, _republished));

        // Assert
        kind.Should().Be(EpisodeMatchKind.None);
    }

    [Fact(DisplayName = "The same stem with a duration outside 2 minutes / 3% is not a match.")]
    public void wide_duration_gap_is_none()
    {
        // Arrange
        var title = _fixture.CreateTitle(6);

        // Act
        var kind = Classify(StoredVideo(title), Audio(title, _length.Add(TimeSpan.FromMinutes(3)), _republished));

        // Assert
        kind.Should().Be(EpisodeMatchKind.None);
    }

    [Fact(DisplayName = "Different leading ordinals are different episodes, even with the same stem and duration.")]
    public void different_ordinals_are_none()
    {
        // Arrange
        var title = _fixture.CreateTitle(6);

        // Act
        var kind = Classify(StoredVideo("48. " + title), Audio("49. " + title, _length, _republished));

        // Assert
        kind.Should().Be(EpisodeMatchKind.None);
    }

    [Fact(DisplayName =
        "Audio released before the video is not republished audio: the release gate still applies.")]
    public void audio_older_than_the_video_is_none()
    {
        // Arrange
        var title = _fixture.CreateTitle(6);

        // Act
        var kind = Classify(StoredVideo("48. " + title), Audio(title, _length, _videoRelease.AddDays(-30)));

        // Assert
        kind.Should().Be(EpisodeMatchKind.None);
    }

    [Fact(DisplayName =
        "The index merge attaches republished audio to the YouTube-only episode instead of adding a duplicate " +
        "(leading ordinal and sentence case, 25:33 against 25:06).")]
    public void merge_attaches_instead_of_adding()
    {
        // Arrange
        var video = StoredVideo("48. The Brainwashing Cult of Joe Dispenza");
        video.Length = new TimeSpan(0, 25, 33);
        var audio = Audio("The brainwashing cult of Joe Dispenza", new TimeSpan(0, 25, 6), _republished);
        var sut = EpisodeDomainTestServices.CreateMerger();

        // Act
        var result = sut.MergeEpisodes(_podcast, [video], [audio]);

        // Assert
        result.AddedEpisodes.Should().BeEmpty();
        result.MergedEpisodes.Should().ContainSingle()
            .Which.Existing.Id.Should().Be(video.Id);
    }

    [Theory(DisplayName =
        "Audio is republished audio only when released more than 30 days after the video: exactly 30 days is not a " +
        "match, anything over 30 days is.")]
    [InlineData(0, EpisodeMatchKind.None)]
    [InlineData(1, EpisodeMatchKind.RepublishedAudio)]
    public void thirty_day_gap_boundary(int secondsOver, EpisodeMatchKind expected)
    {
        // Arrange
        var title = _fixture.CreateTitle(6);
        var released = _videoRelease.AddDays(30).AddSeconds(secondsOver);

        // Act
        var kind = Classify(StoredVideo("48. " + title), Audio(title, _length, released));

        // Assert
        kind.Should().Be(expected);
    }

    [Fact(DisplayName =
        "When this week's video has not arrived, its audio under a recurring title is added as a new episode and does " +
        "not attach to last week's YouTube-only episode, because a week is not republished audio.")]
    public void missing_video_week_is_added_not_attached_to_last_week()
    {
        // Arrange — the video goes up a day ahead of the audio, so last week's video is outside the release window
        _podcast.ReleaseAuthority = Service.YouTube;
        _podcast.YouTubePublicationOffset = TimeSpan.FromDays(-1).Ticks;
        var title = _fixture.CreateTitle(6);
        var lastWeek = StoredVideo(title);
        lastWeek.ReleaseUtc = _republished.AddDays(-8);
        var audio = Audio(title, _length, _republished);
        var sut = EpisodeDomainTestServices.CreateMerger();

        // Act
        var result = sut.MergeEpisodes(_podcast, [lastWeek], [audio]);

        // Assert
        result.MergedEpisodes.Should().BeEmpty();
        result.AddedEpisodes.Should().ContainSingle();
    }

    [Theory(DisplayName =
        "A weekly episode with a recurring title goes to this week's row: a release-aligned match is used and last " +
        "week's YouTube-only episode, matching only as republished audio, does not make it ambiguous.")]
    [InlineData(7)]
    [InlineData(14)]
    [InlineData(35)]
    public void release_aligned_match_wins_over_republished_audio(int daysBetween)
    {
        // Arrange — the video goes up a day ahead of the audio, so last week's video is outside the release window
        _podcast.ReleaseAuthority = Service.YouTube;
        _podcast.YouTubePublicationOffset = TimeSpan.FromDays(-1).Ticks;
        var title = _fixture.CreateTitle(6);
        var current = StoredVideo(title);
        current.ReleaseUtc = _republished.AddDays(-1);
        var previous = StoredVideo(title);
        previous.ReleaseUtc = current.ReleaseUtc.AddDays(-daysBetween);
        var audio = Audio(title, _length, _republished);
        var sut = EpisodeDomainTestServices.CreateMerger();

        // Act
        var result = sut.MergeEpisodes(_podcast, [previous, current], [audio]);

        // Assert
        result.FailedEpisodes.Should().BeEmpty();
        result.AddedEpisodes.Should().BeEmpty();
        result.MergedEpisodes.Should().ContainSingle()
            .Which.Existing.Id.Should().Be(current.Id);
    }
}
