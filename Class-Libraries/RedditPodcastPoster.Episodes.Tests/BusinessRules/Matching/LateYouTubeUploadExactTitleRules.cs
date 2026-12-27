using FluentAssertions;
using RedditPodcastPoster.Episodes.Matching;
using RedditPodcastPoster.Episodes.TestSupport;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.Episodes.Tests.BusinessRules.Matching;

/// <summary>
/// #2076: the late YouTube upload rule (#1806) also applies when the titles are equal apart from case, or identical.
/// </summary>
public class LateYouTubeUploadExactTitleRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly Podcast _podcast;
    private readonly DateTime _audioRelease;
    private readonly DateTime _videoRelease;
    private readonly TimeSpan _length;
    private readonly string _title;

    public LateYouTubeUploadExactTitleRules()
    {
        _podcast = _fixture.CreatePodcast();
        _audioRelease = DomainTestFixture.UtcAtTime(-90, _fixture.CreateNonMidnightTimeOfDay());
        _videoRelease = _audioRelease.AddDays(82);
        _length = TimeSpan.FromMinutes(55);
        _title = $"Episode 44 - {_fixture.CreateTitle(5)}";
    }

    private Episode StoredAudio() =>
        _fixture.CreateStoredEpisode(_podcast, e =>
        {
            e.Title = _title;
            e.Length = _length;
            e.ReleaseUtc = _audioRelease;
            EpisodeServicePresence.SetSpotifyIdentity(e, _fixture.CreateSpotifyId());
        });

    private Episode IncomingVideo(string title) =>
        _fixture.CreateStoredEpisode(_podcast, e =>
        {
            e.Title = title;
            e.Length = _length;
            e.ReleaseUtc = _videoRelease;
            EpisodeServicePresence.SetYouTubeIdentity(e, _fixture.CreateYouTubeId());
        });

    [Theory(DisplayName =
        "A late YouTube upload of a numbered episode matches the stored audio when the titles are identical or " +
        "differ only in case.")]
    [InlineData(false)]
    [InlineData(true)]
    public void late_upload_with_an_equal_title_is_a_heuristic_match(bool differInCase)
    {
        // Arrange
        var stored = StoredAudio();
        var video = IncomingVideo(differInCase ? _title.ToUpperInvariant() : _title);
        var sut = EpisodeDomainTestServices.CreatePlatformMatcher();

        // Act
        var kind = sut.Classify(stored, video, null, _podcast, [stored]);

        // Assert
        kind.Should().Be(EpisodeMatchKind.Heuristic);
    }

    [Theory(DisplayName = "The index merge attaches that late upload to the stored episode instead of adding one.")]
    [InlineData(false)]
    [InlineData(true)]
    public void late_upload_with_an_equal_title_is_merged(bool differInCase)
    {
        // Arrange
        var stored = StoredAudio();
        var video = IncomingVideo(differInCase ? _title.ToLowerInvariant() : _title);
        var sut = EpisodeDomainTestServices.CreateMerger();

        // Act
        var result = sut.MergeEpisodes(_podcast, [stored], [video]);

        // Assert
        result.AddedEpisodes.Should().BeEmpty();
        result.MergedEpisodes.Should().ContainSingle().Which.Existing.Id.Should().Be(stored.Id);
    }
}
