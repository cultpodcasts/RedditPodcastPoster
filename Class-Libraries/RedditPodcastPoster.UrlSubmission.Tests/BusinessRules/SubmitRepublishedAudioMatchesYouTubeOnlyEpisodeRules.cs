using FluentAssertions;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Matching;
using RedditPodcastPoster.UrlSubmission.Models;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules;

/// <summary>
/// #1888: Scott Carney Investigates. The series stored the YouTube-only episode
/// <c>48. The Brainwashing Cult of Joe Dispenza</c> (0:25:33); the same recording was later published on Spotify as
/// <c>The brainwashing cult of Joe Dispenza</c> (0:25:06), years after the video. Submit URL created a second episode
/// because the title carried a leading ordinal and a case difference and no release window can hold. The evidence
/// that stands in for the release window is an equal title stem and a tight duration, so the bar is strict.
/// Release gaps are relative to today so the rule is shown to hold for any gap.
/// </summary>
public class SubmitRepublishedAudioMatchesYouTubeOnlyEpisodeRules
{
    private const string PodcastName = "Scott Carney Investigates";
    private const string StoredTitle = "48. The Brainwashing Cult of Joe Dispenza";
    private const string SpotifyTitle = "The brainwashing cult of Joe Dispenza";

    private static readonly TimeSpan StoredLength = new(0, 25, 33);
    private static readonly TimeSpan SpotifyLength = new(0, 25, 6);

    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly Podcast _podcast;
    private readonly DateTime _videoRelease = DomainTestFixture.UtcAtTime(-900, new TimeSpan(14, 12, 0));
    private readonly DateTime _spotifyRelease = DomainTestFixture.UtcAtTime(-1, TimeSpan.Zero);

    public SubmitRepublishedAudioMatchesYouTubeOnlyEpisodeRules()
    {
        _podcast = _fixture.CreatePodcast(p => p.Name = PodcastName);
    }

    private IEpisodeHelper Sut => _mocker.CreateInstance<EpisodeHelper>();

    [Fact(DisplayName =
        "A Spotify submit attaches to a stored YouTube-only episode, however long after the video it was " +
        "published, when the titles have the same stem apart from a leading episode number and case and the " +
        "durations are within the cross-platform band, because the same recording re-published later " +
        "must not become a second episode.")]
    public void spotify_submit_matches_youtube_only_episode_with_numbered_title_and_late_release()
    {
        // Arrange
        var stored = Stored(StoredTitle, StoredLength);
        var item = SpotifySubmit(SpotifyTitle, SpotifyLength);

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        (_spotifyRelease - _videoRelease).TotalDays.Should().BeGreaterThan(800);
        (StoredLength - SpotifyLength).TotalSeconds.Should().BeLessThan(60);
        result.Should().BeTrue();
    }

    [Fact(DisplayName =
        "A Spotify submit does not match a stored YouTube-only episode with the same stem when the durations " +
        "differ by minutes, because a different cut is not the same recording.")]
    public void spotify_submit_with_a_duration_minutes_apart_does_not_match()
    {
        // Arrange
        var stored = Stored(StoredTitle, StoredLength);
        var item = SpotifySubmit(SpotifyTitle, StoredLength + TimeSpan.FromMinutes(6));

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        result.Should().BeFalse();
    }

    [Fact(DisplayName =
        "A Spotify submit does not match a stored YouTube-only episode with a different title stem and the same " +
        "duration, because equal length alone does not identify an episode.")]
    public void spotify_submit_with_a_different_stem_does_not_match()
    {
        // Arrange
        var stored = Stored(StoredTitle, StoredLength);
        var item = SpotifySubmit("The brainwashing cult of Jane Roe", SpotifyLength);

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        result.Should().BeFalse();
    }

    [Fact(DisplayName =
        "A Spotify submit does not match a stored YouTube-only episode when both titles carry different " +
        "episode numbers, because two numbered episodes are never the same episode.")]
    public void spotify_submit_with_a_different_leading_number_does_not_match()
    {
        // Arrange
        var stored = Stored(StoredTitle, StoredLength);
        var item = SpotifySubmit("49. The brainwashing cult of Joe Dispenza", SpotifyLength);

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        result.Should().BeFalse();
    }

    [Fact(DisplayName =
        "A Spotify submit does not match a stored YouTube-only episode when the title stem is too short to " +
        "identify an episode (a recurring 'Q and A' or 'Bonus' title), because a short stem and a similar " +
        "length recur across a series.")]
    public void spotify_submit_with_a_short_generic_stem_does_not_match()
    {
        // Arrange
        var stored = Stored("12. Bonus Episode", StoredLength);
        var item = SpotifySubmit("Bonus episode", SpotifyLength);

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        result.Should().BeFalse();
    }

    [Fact(DisplayName =
        "A Spotify submit does not match a stored YouTube-only episode that already holds a different Spotify " +
        "episode, because that episode already has its audio.")]
    public void spotify_submit_does_not_match_an_episode_holding_a_different_spotify_id()
    {
        // Arrange
        var stored = Stored(StoredTitle, StoredLength);
        EpisodeServicePresence.SetSpotifyIdentity(stored, _fixture.CreateSpotifyId());
        var item = SpotifySubmit(SpotifyTitle, SpotifyLength);

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        result.Should().BeFalse();
    }

    [Fact(DisplayName =
        "An Apple submit attaches to a stored YouTube-only episode with the same stem apart from a leading episode " +
        "number and case and a duration within the cross-platform band, as a Spotify submit does, because the rule " +
        "covers both audio platforms.")]
    public void apple_submit_matches_youtube_only_episode_with_numbered_title_and_late_release()
    {
        // Arrange
        var stored = Stored(StoredTitle, StoredLength);
        var item = AppleSubmit(SpotifyTitle, SpotifyLength);

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        result.Should().BeTrue();
    }

    [Theory(DisplayName =
        "A Spotify submit does not match a stored YouTube-only episode when either duration is zero (unknown), " +
        "because without both lengths there is no evidence to stand in for the release window.")]
    [InlineData(true)]
    [InlineData(false)]
    public void spotify_submit_with_an_unknown_duration_does_not_match(bool storedLengthUnknown)
    {
        // Arrange
        var stored = Stored(StoredTitle, storedLengthUnknown ? TimeSpan.Zero : StoredLength);
        var item = SpotifySubmit(SpotifyTitle, storedLengthUnknown ? SpotifyLength : TimeSpan.Zero);

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        result.Should().BeFalse();
    }

    [Fact(DisplayName =
        "A Spotify submit does not match a stored YouTube-only episode that already holds a Spotify URL, " +
        "because that episode already has its audio even when it has no Spotify id.")]
    public void spotify_submit_does_not_match_an_episode_already_holding_a_spotify_url()
    {
        // Arrange
        var stored = Stored(StoredTitle, StoredLength);
        stored.Services ??= new Dictionary<string, ServiceLink>();
        stored.Services[ServiceKeys.Spotify] = new ServiceLink
            { Url = _fixture.DefaultSpotifyUrl(_fixture.CreateSpotifyId()) };
        var item = SpotifySubmit(SpotifyTitle, SpotifyLength);

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        result.Should().BeFalse();
    }

    [Fact(DisplayName =
        "A Spotify submit does not match a stored YouTube-only episode when the podcast's episode-match regex says " +
        "the episode numbers differ, because a regex verdict of Different wins over an equal title stem, as for " +
        "a late YouTube upload.")]
    public void spotify_submit_respects_an_episode_match_regex_verdict_of_different()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p =>
        {
            p.Name = PodcastName;
            p.EpisodeMatchRegex = @"(?i)\bpt(?'episodematch'\d+)\b";
        });
        var stored = _fixture.CreateStoredEpisodeWithYouTubeOnly(
            podcast, _videoRelease, StoredLength, "The brainwashing cult of Joe Dispenza pt6");
        var item = SpotifySubmit(podcast, "The brainwashing cult of Joe Dispenza pt7", SpotifyLength);

        // Act
        var result = Sut.IsMatchingEpisode(stored, item);

        // Assert
        result.Should().BeFalse();
    }

    private Episode Stored(string title, TimeSpan length) =>
        _fixture.CreateStoredEpisodeWithYouTubeOnly(_podcast, _videoRelease, length, title);

    private CategorisedItem SpotifySubmit(string title, TimeSpan length) => SpotifySubmit(_podcast, title, length);

    private CategorisedItem SpotifySubmit(Podcast podcast, string title, TimeSpan length)
    {
        var spotifyId = _fixture.CreateSpotifyId();
        var spotify = new CategorisedSpotifyItem(
            _fixture.CreateSpotifyId(), spotifyId, podcast.Name, string.Empty, string.Empty,
            title, string.Empty, _spotifyRelease, length, _fixture.DefaultSpotifyUrl(spotifyId), false, null);
        return new CategorisedItem(podcast, [], null, spotify, null, null, null, Service.Spotify);
    }

    private CategorisedItem AppleSubmit(string title, TimeSpan length)
    {
        var appleId = _fixture.CreateAppleId();
        var apple = new CategorisedAppleItem(_fixture.CreateAppleId(), appleId, _podcast.Name, string.Empty,
            string.Empty, title, string.Empty, _spotifyRelease, length, _fixture.DefaultAppleUrl(appleId), false,
            null);
        return new CategorisedItem(_podcast, [], null, null, apple, null, null, Service.Apple);
    }
}
