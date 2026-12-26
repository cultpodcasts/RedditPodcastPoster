using FluentAssertions;
using RedditPodcastPoster.Episodes.TestSupport;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.Episodes.Tests.BusinessRules.Matching;

/// <summary>
/// #2107 (Jon, 26 Dec 2026): a weekly show with a recurring title, last week's row holds only the video, and this week's video is
/// missing. This week's audio must be its own episode.
/// </summary>
public class MissingVideoWeekRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly Podcast _podcast;
    private readonly DateTime _thisWeek;
    private readonly TimeSpan _length;
    private readonly string _title;

    public MissingVideoWeekRules()
    {
        _podcast = _fixture.CreatePodcast();
        _podcast.YouTubePublicationOffset = null;
        _thisWeek = DomainTestFixture.UtcAtTime(-2, _fixture.CreateNonMidnightTimeOfDay());
        _length = TimeSpan.FromMinutes(45);
        _title = _fixture.CreateTitle(6);
    }

    [Theory(DisplayName =
        "When this week's video is missing, this week's audio under a recurring title is added as a new episode and " +
        "does not attach to the video released a week earlier.")]
    [InlineData(null)]
    [InlineData(Service.YouTube)]
    public void audio_does_not_attach_to_last_weeks_video(Service? authority)
    {
        // Arrange
        _podcast.ReleaseAuthority = authority;
        var lastWeek = Video(_thisWeek.AddDays(-7));
        var audio = Audio(_thisWeek);
        var sut = EpisodeDomainTestServices.CreateMerger();

        // Act
        var result = sut.MergeEpisodes(_podcast, [lastWeek, .. WeeklyHistory()], [audio]);

        // Assert
        result.MergedEpisodes.Should().BeEmpty();
        result.AddedEpisodes.Should().ContainSingle();
    }

    [Theory(DisplayName =
        "Audio released less than the show's usual release interval after a video-only episode still attaches to it.")]
    [InlineData(0)]
    [InlineData(2)]
    public void audio_within_the_usual_interval_attaches(int daysAfterVideo)
    {
        // Arrange
        var video = Video(_thisWeek.AddDays(-daysAfterVideo));
        var sut = EpisodeDomainTestServices.CreateMerger();

        // Act
        var result = sut.MergeEpisodes(_podcast, [video, .. WeeklyHistory()], [Audio(_thisWeek)]);

        // Assert
        result.MergedEpisodes.Should().ContainSingle().Which.Existing.Id.Should().Be(video.Id);
        result.AddedEpisodes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A show with too few stored releases has no usual release interval, so audio still attaches as before.")]
    public void unknown_interval_refuses_nothing()
    {
        // Arrange
        var video = Video(_thisWeek.AddDays(-7));
        var sut = EpisodeDomainTestServices.CreateMerger();

        // Act
        var result = sut.MergeEpisodes(_podcast, [video, .. WeeklyHistory().Take(1)], [Audio(_thisWeek)]);

        // Assert
        result.MergedEpisodes.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "The gap is counted from when the video's audio was expected, so a show whose audio is set to follow its " +
        "video by a week still attaches that audio.")]
    public void configured_publishing_offset_is_allowed_for()
    {
        // Arrange
        _podcast.ReleaseAuthority = Service.YouTube;
        _podcast.YouTubePublicationOffset = TimeSpan.FromDays(-7).Ticks;
        var video = Video(_thisWeek.AddDays(-7));
        var sut = EpisodeDomainTestServices.CreateMerger();

        // Act
        var result = sut.MergeEpisodes(_podcast, [video, .. WeeklyHistory()], [Audio(_thisWeek)]);

        // Assert
        result.MergedEpisodes.Should().ContainSingle().Which.Existing.Id.Should().Be(video.Id);
    }

    [Fact(DisplayName =
        "Republished audio still attaches to a much older video-only episode when the show has a usual release " +
        "interval, because republished audio is its own rule (#1889).")]
    public void republished_audio_is_unchanged()
    {
        // Arrange
        var video = Video(_thisWeek.AddDays(-90));
        var sut = EpisodeDomainTestServices.CreateMerger();

        // Act
        var result = sut.MergeEpisodes(_podcast, [video, .. WeeklyHistory()], [Audio(_thisWeek)]);

        // Assert
        result.MergedEpisodes.Should().ContainSingle().Which.Existing.Id.Should().Be(video.Id);
    }

    [Fact(DisplayName =
        "The refusal covers video-only episodes: an episode that already holds audio from another service still " +
        "receives a later service's audio as before.")]
    public void episode_with_audio_is_unchanged()
    {
        // Arrange
        var video = Video(_thisWeek.AddDays(-7));
        EpisodeServicePresence.SetAppleIdentity(video, _fixture.CreateAppleId());
        var sut = EpisodeDomainTestServices.CreateMerger();

        // Act
        var result = sut.MergeEpisodes(_podcast, [video, .. WeeklyHistory()], [Audio(_thisWeek)]);

        // Assert
        result.MergedEpisodes.Should().ContainSingle().Which.Existing.Id.Should().Be(video.Id);
    }

    private Episode Video(DateTime release) =>
        _fixture.CreateStoredEpisode(_podcast, e =>
        {
            e.Title = _title;
            e.Length = _length;
            e.ReleaseUtc = release;
            EpisodeServicePresence.SetYouTubeIdentity(e, _fixture.CreateYouTubeId());
        });

    private Episode Audio(DateTime release) =>
        _fixture.CreateStoredEpisode(_podcast, e =>
        {
            e.Title = _title;
            e.Length = _length;
            e.ReleaseUtc = release;
            EpisodeServicePresence.SetSpotifyIdentity(e, _fixture.CreateSpotifyId());
        });

    /// <summary>Earlier weeks, each already holding both its video and its audio.</summary>
    private List<Episode> WeeklyHistory() =>
        Enumerable.Range(2, 4).Select(week =>
        {
            var episode = Video(_thisWeek.AddDays(-7 * week));
            EpisodeServicePresence.SetSpotifyIdentity(episode, _fixture.CreateSpotifyId());
            return episode;
        }).ToList();
}
