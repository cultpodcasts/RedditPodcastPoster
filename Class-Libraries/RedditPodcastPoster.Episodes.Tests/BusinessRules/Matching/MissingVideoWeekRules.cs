using FluentAssertions;
using RedditPodcastPoster.Episodes.TestSupport;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.Episodes.Tests.BusinessRules.Matching;

/// <summary>
/// #2107: a weekly show with a recurring title, last week's row holds only the video, and this week's video is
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
        var lastWeek = _fixture.CreateStoredEpisode(_podcast, e =>
        {
            e.Title = _title;
            e.Length = _length;
            e.ReleaseUtc = _thisWeek.AddDays(-7);
            EpisodeServicePresence.SetYouTubeIdentity(e, _fixture.CreateYouTubeId());
        });
        var audio = _fixture.CreateStoredEpisode(_podcast, e =>
        {
            e.Title = _title;
            e.Length = _length;
            e.ReleaseUtc = _thisWeek;
            EpisodeServicePresence.SetSpotifyIdentity(e, _fixture.CreateSpotifyId());
        });
        var sut = EpisodeDomainTestServices.CreateMerger();

        // Act
        var result = sut.MergeEpisodes(_podcast, [lastWeek], [audio]);

        // Assert
        result.MergedEpisodes.Should().BeEmpty();
        result.AddedEpisodes.Should().ContainSingle();
    }
}
