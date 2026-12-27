using FluentAssertions;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Matching;
using RedditPodcastPoster.UrlSubmission.Models;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules;

/// <summary>
/// #1806: a curator submitting a YouTube URL uploaded months after the audio episode. The submit matcher
/// shares the indexer's late-upload rule (same <c>Episode N</c>, same title stem, duration inside the
/// YouTube-audio band) because a submitted URL is explicit curator intent for that episode and the
/// release windows cannot hold for a late upload. Public incident values, fixed dates on purpose.
/// </summary>
public class SubmitLateYouTubeUploadEpisodeNumberRules
{
    private const string PodcastName = "The Cult on the Cape";
    private const string AudioTitle = "Episode 44 Stories from the Stand";
    private const string YouTubeTitle = "The Cult on the Cape | Episode 44 - Stories from the Stand";

    private static readonly DateTime AudioRelease = new(2026, 9, 22, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime YouTubeRelease = new(2026, 12, 13, 21, 3, 17, DateTimeKind.Utc);
    private static readonly TimeSpan AudioLength = new(0, 32, 37);
    private static readonly TimeSpan YouTubeLength = new(0, 32, 38);

    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly Podcast _podcast;

    public SubmitLateYouTubeUploadEpisodeNumberRules()
    {
        _podcast = _fixture.CreatePodcast(p => p.Name = PodcastName);
    }

    private IEpisodeHelper Sut => _mocker.CreateInstance<EpisodeHelper>();

    [Fact(DisplayName =
        "A YouTube submit with the same Episode N, title stem and in-band duration as a stored audio episode " +
        "attaches to it however late the upload, because a submitted URL is explicit curator intent and " +
        "the release windows cannot hold for a video uploaded months after the audio.")]
    public void late_youtube_submit_with_same_episode_number_matches_stored_audio_episode()
    {
        // Arrange
        var stored = StoredAudio(AudioTitle, AudioLength);
        var item = YouTubeSubmit(YouTubeTitle, YouTubeRelease, YouTubeLength);

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        (YouTubeRelease - AudioRelease).TotalDays.Should().BeGreaterThan(80);
        result.Should().BeTrue();
    }

    [Fact(DisplayName =
        "A late YouTube submit with a different Episode N number does not match the stored audio episode, " +
        "because two numbered episodes are never the same episode.")]
    public void late_youtube_submit_with_a_different_number_does_not_match()
    {
        // Arrange
        var stored = StoredAudio(AudioTitle, AudioLength);
        var item = YouTubeSubmit(
            "The Cult on the Cape | Episode 45 - Stories from the Stand", YouTubeRelease, YouTubeLength);

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        result.Should().BeFalse();
    }

    [Fact(DisplayName =
        "A late YouTube submit with the same Episode N but a different title stem does not match, " +
        "because the number alone does not identify an episode.")]
    public void late_youtube_submit_with_a_different_stem_does_not_match()
    {
        // Arrange
        var stored = StoredAudio(AudioTitle, AudioLength);
        var item = YouTubeSubmit(
            "The Cult on the Cape | Episode 44 - Gardening Basics Revisited", YouTubeRelease, YouTubeLength);

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        result.Should().BeFalse();
    }

    [Fact(DisplayName =
        "A late YouTube submit with the same Episode N and stem but a duration far outside the YouTube-audio " +
        "band does not match, because it is not the same recording.")]
    public void late_youtube_submit_with_a_duration_outside_the_band_does_not_match()
    {
        // Arrange
        var stored = StoredAudio(AudioTitle, AudioLength);
        var item = YouTubeSubmit(YouTubeTitle, YouTubeRelease, AudioLength + TimeSpan.FromMinutes(20));

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        result.Should().BeFalse();
    }

    [Fact(DisplayName =
        "A late YouTube submit of Part 1 does not match the stored Part 2 of the same numbered episode, " +
        "because a different part is a different episode.")]
    public void late_youtube_submit_with_a_different_part_does_not_match()
    {
        // Arrange
        var stored = StoredAudio("Episode 44 Stories from the Stand Part 2", AudioLength);
        var item = YouTubeSubmit(
            "The Cult on the Cape | Episode 44 - Stories from the Stand Part 1", YouTubeRelease, YouTubeLength);

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        result.Should().BeFalse();
    }

    [Fact(DisplayName =
        "A late YouTube submit does not match a stored episode that already holds a different YouTube video, " +
        "because the stored episode already has its video.")]
    public void late_youtube_submit_does_not_match_an_episode_holding_a_different_youtube_id()
    {
        // Arrange
        var stored = StoredAudio(AudioTitle, AudioLength);
        EpisodeServicePresence.SetYouTubeIdentity(stored, _fixture.CreateYouTubeId());
        var item = YouTubeSubmit(YouTubeTitle, YouTubeRelease, YouTubeLength);

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        result.Should().BeFalse();
    }

    [Fact(DisplayName =
        "A late Spotify submit does not use the late-upload rule against a stored YouTube-only episode, " +
        "because the rule is for a YouTube video enriching stored audio.")]
    public void late_spotify_submit_does_not_use_the_late_upload_rule()
    {
        // Arrange
        var stored = _fixture.CreateStoredEpisodeWithYouTubeOnly(
            _podcast, YouTubeRelease, YouTubeLength, YouTubeTitle);
        var spotifyId = _fixture.CreateSpotifyId();
        // 3m38s apart: inside the late-upload band (5 min) but outside the tight republished-audio band (#1888, 2 min / 3%).
        var spotifyLength = YouTubeLength - new TimeSpan(0, 3, 38);
        var spotify = new CategorisedSpotifyItem(
            _fixture.CreateSpotifyId(), spotifyId, _podcast.Name, string.Empty, string.Empty,
            AudioTitle, string.Empty, AudioRelease, spotifyLength, _fixture.DefaultSpotifyUrl(spotifyId), false, null);
        var item = new CategorisedItem(_podcast, [stored], null, spotify, null, null, null, Service.Spotify);

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        result.Should().BeFalse();
    }

    private Episode StoredAudio(string title, TimeSpan length)
    {
        var spotifyId = _fixture.CreateSpotifyId();
        var appleId = _fixture.CreateAppleId();
        return _fixture.BuildEpisode()
            .WithPodcast(_podcast)
            .WithTitle(title)
            .WithRelease(AudioRelease)
            .WithLength(length)
            .WithSpotify(spotifyId, _fixture.DefaultSpotifyUrl(spotifyId))
            .WithApple(appleId, _fixture.DefaultAppleUrl(appleId))
            .Create();
    }

    private CategorisedItem YouTubeSubmit(string title, DateTime release, TimeSpan length)
    {
        var youTubeId = _fixture.CreateYouTubeId();
        var youTube = new CategorisedYouTubeItem(
            _fixture.CreateYouTubeChannelId(), youTubeId, _podcast.Name, string.Empty, string.Empty,
            title, string.Empty, release, length, _fixture.DefaultYouTubeUrl(youTubeId), false, null, null);
        return new CategorisedItem(_podcast, [], null, null, null, youTube, null, Service.YouTube);
    }
}
