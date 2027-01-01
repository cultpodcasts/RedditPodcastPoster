using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Apple.Categorisers;
using RedditPodcastPoster.PodcastServices.Apple.Models;
using RedditPodcastPoster.PodcastServices.Spotify.Categorisers;
using RedditPodcastPoster.PodcastServices.Spotify.Models;
using RedditPodcastPoster.PodcastServices.YouTube.Models;
using RedditPodcastPoster.PodcastServices.YouTube.Services;
using RedditPodcastPoster.UrlSubmission;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Tests.Support;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.Abstractions.Categorisers;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>
/// MatchOtherServices must narrow Spotify/Apple lookups with ReleasedSince derived from the
/// authority platform release (Apple −1 day; YouTube ± publishing delay as coded).
/// </summary>
public class UrlCategoriserReleasedSinceRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    public UrlCategoriserReleasedSinceRules()
    {
        _mocker.Use<INonPodcastServiceAdapterResolver>(NonPodcastSubmitAdapterResolverSupport.Create());
        _mocker.Use<IEpisodeRepository>(new InMemoryEpisodeRepository());
    }

    [Fact(DisplayName =
        "When MatchOtherServices resolves Spotify from an Apple URL, ReleasedSince is the Apple release minus one day " +
        "because date-scoped Spotify name search must stay near the Apple publish window.")]
    public async Task Apple_authority_sets_spotify_released_since_to_release_minus_one_day()
    {
        // Arrange
        var release = DomainTestFixture.UtcAtTime(-2, TimeSpan.FromHours(14));
        var appleUrl = new Uri($"https://podcasts.apple.com/us/podcast/x/id{_fixture.CreateAppleId()}?i={_fixture.CreateAppleId()}");
        IndexingContext? capturedContext = null;
        _mocker.GetMock<IAppleUrlCategoriser>()
            .Setup(x => x.Resolve(
                It.IsAny<PodcastBase?>(),
                It.IsAny<IEnumerable<Episode>>(),
                appleUrl,
                It.IsAny<IndexingContext>()))
            .ReturnsAsync(CreateAppleItem(appleUrl, release));

        _mocker.GetMock<ISpotifyUrlCategoriser>()
            .Setup(x => x.Resolve(
                It.IsAny<PodcastServiceSearchCriteria>(),
                It.IsAny<PodcastBase?>(),
                It.IsAny<IndexingContext>()))
            .Callback<PodcastServiceSearchCriteria, PodcastBase?, IndexingContext>((_, _, ctx) =>
                capturedContext = ctx)
            .ReturnsAsync((ResolvedSpotifyItem?)null);

        var sut = _mocker.CreateInstance<UrlCategoriser>();
        var podcast = _fixture.CreatePodcast(p => p.SpotifyId = string.Empty);

        // Act
        await sut.Categorise(podcast, appleUrl, new IndexingContext(), matchOtherServices: true);

        // Assert
        capturedContext.Should().NotBeNull();
        capturedContext!.ReleasedSince.Should().Be(release.AddDays(-1));
    }

    [Fact(DisplayName =
        "When MatchOtherServices resolves Spotify from a YouTube URL, ReleasedSince is the YouTube release minus the podcast publishing delay " +
        "because audio catalogues lag (or lead) YouTube by the configured offset.")]
    public async Task YouTube_authority_sets_spotify_released_since_to_release_minus_publishing_delay()
    {
        // Arrange
        var delay = TimeSpan.FromHours(9);
        var release = DomainTestFixture.UtcAtTime(-3, TimeSpan.FromHours(11));
        var youTubeId = _fixture.CreateYouTubeId();
        var youTubeUrl = new Uri($"https://www.youtube.com/watch?v={youTubeId}");
        IndexingContext? capturedContext = null;

        _mocker.GetMock<IYouTubeUrlCategoriser>()
            .Setup(x => x.Resolve(
                It.IsAny<PodcastBase?>(),
                It.IsAny<IList<Episode>>(),
                youTubeUrl,
                It.IsAny<IndexingContext>()))
            .ReturnsAsync(CreateYouTubeItem(youTubeUrl, youTubeId, release));

        _mocker.GetMock<ISpotifyUrlCategoriser>()
            .Setup(x => x.Resolve(
                It.IsAny<PodcastServiceSearchCriteria>(),
                It.IsAny<PodcastBase?>(),
                It.IsAny<IndexingContext>()))
            .Callback<PodcastServiceSearchCriteria, PodcastBase?, IndexingContext>((_, _, ctx) =>
                capturedContext = ctx)
            .ReturnsAsync((ResolvedSpotifyItem?)null);

        var sut = _mocker.CreateInstance<UrlCategoriser>();
        var podcast = _fixture.CreatePodcast(p =>
        {
            p.SpotifyId = string.Empty;
            p.YouTubeChannelId = _fixture.CreateYouTubeChannelId();
            p.YouTubePublicationOffset = delay.Ticks;
        });

        // Act
        await sut.Categorise(podcast, youTubeUrl, new IndexingContext(), matchOtherServices: true);

        // Assert
        capturedContext.Should().NotBeNull();
        capturedContext!.ReleasedSince.Should().Be(release.Subtract(delay));
    }

    [Fact(DisplayName =
        "When MatchOtherServices resolves an unattached YouTube URL, ReleasedSince is the YouTube release minus the default matching delay " +
        "because Apple and other catalogue-floor walks use that floor, while Spotify episode match uses the title-search band.")]
    public async Task YouTube_authority_without_podcast_sets_spotify_released_since_to_release_minus_default_delay()
    {
        // Arrange
        var release = DomainTestFixture.UtcAtTime(0, TimeSpan.FromHours(10));
        var youTubeId = _fixture.CreateYouTubeId();
        var youTubeUrl = new Uri($"https://www.youtube.com/watch?v={youTubeId}");
        IndexingContext? capturedContext = null;

        _mocker.GetMock<IYouTubeUrlCategoriser>()
            .Setup(x => x.Resolve(
                It.IsAny<PodcastBase?>(),
                It.IsAny<IList<Episode>>(),
                youTubeUrl,
                It.IsAny<IndexingContext>()))
            .ReturnsAsync(CreateYouTubeItem(youTubeUrl, youTubeId, release));

        _mocker.GetMock<ISpotifyUrlCategoriser>()
            .Setup(x => x.Resolve(
                It.IsAny<PodcastServiceSearchCriteria>(),
                It.IsAny<PodcastBase?>(),
                It.IsAny<IndexingContext>()))
            .Callback<PodcastServiceSearchCriteria, PodcastBase?, IndexingContext>((_, _, ctx) =>
                capturedContext = ctx)
            .ReturnsAsync((ResolvedSpotifyItem?)null);

        var sut = _mocker.CreateInstance<UrlCategoriser>();

        // Act
        await sut.Categorise(null, youTubeUrl, new IndexingContext(), matchOtherServices: true);

        // Assert
        capturedContext.Should().NotBeNull();
        capturedContext!.ReleasedSince.Should().Be(
            release.Subtract(Constants.DefaultMatchingPodcastYouTubePublishingDelay));
    }

    [Fact(DisplayName =
        "When MatchOtherServices resolves Apple from a YouTube URL, ReleasedSince is the YouTube release minus the podcast publishing delay " +
        "so Apple catalogue paging can early-stop near the audio window instead of walking thousands of episodes.")]
    public async Task YouTube_authority_sets_apple_released_since_to_release_minus_publishing_delay()
    {
        // Arrange
        var delay = TimeSpan.FromHours(4);
        var release = DomainTestFixture.UtcAtTime(-1, TimeSpan.FromHours(15));
        var youTubeId = _fixture.CreateYouTubeId();
        var youTubeUrl = new Uri($"https://www.youtube.com/watch?v={youTubeId}");
        IndexingContext? capturedContext = null;

        _mocker.GetMock<IYouTubeUrlCategoriser>()
            .Setup(x => x.Resolve(
                It.IsAny<PodcastBase?>(),
                It.IsAny<IList<Episode>>(),
                youTubeUrl,
                It.IsAny<IndexingContext>()))
            .ReturnsAsync(CreateYouTubeItem(youTubeUrl, youTubeId, release));

        _mocker.GetMock<IAppleUrlCategoriser>()
            .Setup(x => x.Resolve(
                It.IsAny<PodcastServiceSearchCriteria>(),
                It.IsAny<PodcastBase?>(),
                It.IsAny<IndexingContext>()))
            .Callback<PodcastServiceSearchCriteria, PodcastBase?, IndexingContext>((_, _, ctx) =>
                capturedContext = ctx)
            .ReturnsAsync((ResolvedAppleItem?)null);

        _mocker.GetMock<ISpotifyUrlCategoriser>()
            .Setup(x => x.Resolve(
                It.IsAny<PodcastServiceSearchCriteria>(),
                It.IsAny<PodcastBase?>(),
                It.IsAny<IndexingContext>()))
            .ReturnsAsync((ResolvedSpotifyItem?)null);

        var sut = _mocker.CreateInstance<UrlCategoriser>();
        var podcast = _fixture.CreatePodcast(p =>
        {
            p.AppleId = null;
            p.SpotifyId = string.Empty;
            p.YouTubeChannelId = _fixture.CreateYouTubeChannelId();
            p.YouTubePublicationOffset = delay.Ticks;
        });

        // Act
        await sut.Categorise(podcast, youTubeUrl, new IndexingContext(), matchOtherServices: true);

        // Assert
        capturedContext.Should().NotBeNull();
        capturedContext!.ReleasedSince.Should().Be(release.Subtract(delay));
    }

    [Fact(DisplayName =
        "When MatchOtherServices resolves Apple from a Spotify URL, ReleasedSince is the Spotify release minus one day " +
        "so Apple catalogue paging stays near the audio publish window on SubmitUrl -m.")]
    public async Task Spotify_authority_sets_apple_released_since_to_release_minus_one_day()
    {
        // Arrange
        var release = DomainTestFixture.UtcAtTime(-2, TimeSpan.FromHours(10));
        var spotifyId = _fixture.CreateSpotifyId();
        var spotifyUrl = new Uri($"https://open.spotify.com/episode/{spotifyId}");
        IndexingContext? capturedContext = null;

        _mocker.GetMock<ISpotifyUrlCategoriser>()
            .Setup(x => x.Resolve(
                It.IsAny<PodcastBase?>(),
                It.IsAny<IEnumerable<Episode>>(),
                spotifyUrl,
                It.IsAny<IndexingContext>()))
            .ReturnsAsync(CreateSpotifyItem(spotifyUrl, spotifyId, release));

        _mocker.GetMock<IAppleUrlCategoriser>()
            .Setup(x => x.Resolve(
                It.IsAny<PodcastServiceSearchCriteria>(),
                It.IsAny<PodcastBase?>(),
                It.IsAny<IndexingContext>()))
            .Callback<PodcastServiceSearchCriteria, PodcastBase?, IndexingContext>((_, _, ctx) =>
                capturedContext = ctx)
            .ReturnsAsync((ResolvedAppleItem?)null);

        var sut = _mocker.CreateInstance<UrlCategoriser>();
        var podcast = _fixture.CreatePodcast(p =>
        {
            p.AppleId = null;
            p.SpotifyId = spotifyId;
            p.YouTubeChannelId = string.Empty;
        });

        // Act
        await sut.Categorise(podcast, spotifyUrl, new IndexingContext(), matchOtherServices: true);

        // Assert
        capturedContext.Should().NotBeNull();
        capturedContext!.ReleasedSince.Should().Be(release.AddDays(-1));
    }

    [Fact(DisplayName =
        "When MatchOtherServices resolves YouTube from a Spotify URL, ReleasedSince is the Spotify release plus the podcast publishing delay " +
        "because YouTube often appears after the audio release by the configured offset.")]
    public async Task Spotify_authority_sets_youtube_released_since_to_release_plus_publishing_delay()
    {
        // Arrange
        var delay = TimeSpan.FromHours(6);
        var release = DomainTestFixture.UtcAtTime(-4, TimeSpan.FromHours(8));
        var spotifyId = _fixture.CreateSpotifyId();
        var spotifyUrl = new Uri($"https://open.spotify.com/episode/{spotifyId}");
        IndexingContext? capturedContext = null;

        _mocker.GetMock<ISpotifyUrlCategoriser>()
            .Setup(x => x.Resolve(
                It.IsAny<PodcastBase?>(),
                It.IsAny<IEnumerable<Episode>>(),
                spotifyUrl,
                It.IsAny<IndexingContext>()))
            .ReturnsAsync(CreateSpotifyItem(spotifyUrl, spotifyId, release));

        _mocker.GetMock<IYouTubeUrlCategoriser>()
            .Setup(x => x.Resolve(
                It.IsAny<PodcastServiceSearchCriteria>(),
                It.IsAny<PodcastBase?>(),
                It.IsAny<IList<Episode>>(),
                It.IsAny<IndexingContext>()))
            .Callback<PodcastServiceSearchCriteria, PodcastBase?, IList<Episode>, IndexingContext>((_, _, _, ctx) =>
                capturedContext = ctx)
            .ReturnsAsync((ResolvedYouTubeItem?)null);

        _mocker.GetMock<IAppleUrlCategoriser>()
            .Setup(x => x.Resolve(
                It.IsAny<PodcastServiceSearchCriteria>(),
                It.IsAny<PodcastBase?>(),
                It.IsAny<IndexingContext>()))
            .ReturnsAsync((ResolvedAppleItem?)null);

        var sut = _mocker.CreateInstance<UrlCategoriser>();
        var podcast = _fixture.CreatePodcast(p =>
        {
            p.SpotifyId = _fixture.CreateSpotifyId();
            p.YouTubeChannelId = string.Empty;
            p.AppleId = null;
            p.YouTubePublicationOffset = delay.Ticks;
        });

        // Act
        await sut.Categorise(podcast, spotifyUrl, new IndexingContext(), matchOtherServices: true);

        // Assert
        capturedContext.Should().NotBeNull();
        capturedContext!.ReleasedSince.Should().Be(release.Add(delay));
    }

    private ResolvedAppleItem CreateAppleItem(Uri url, DateTime release) =>
        new(
            showId: _fixture.CreateAppleId(),
            episodeId: _fixture.CreateAppleId(),
            showName: _fixture.CreateTitle(),
            showDescription: _fixture.CreateTitle(),
            publisher: _fixture.CreateTitle(),
            episodeTitle: _fixture.CreateTitle(),
            episodeDescription: _fixture.CreateTitle(),
            release: release,
            duration: _fixture.CreateDuration(),
            url: url,
            @explicit: false,
            image: null);

    private ResolvedYouTubeItem CreateYouTubeItem(Uri url, string episodeId, DateTime release) =>
        new(
            showId: _fixture.CreateYouTubeChannelId(),
            episodeId: episodeId,
            showName: _fixture.CreateTitle(),
            showDescription: _fixture.CreateTitle(),
            publisher: _fixture.CreateTitle(),
            episodeTitle: _fixture.CreateTitle(),
            episodeDescription: _fixture.CreateTitle(),
            release: release,
            duration: _fixture.CreateDuration(),
            url: url,
            @explicit: false,
            image: null,
            playlistId: null);

    private ResolvedSpotifyItem CreateSpotifyItem(Uri url, string episodeId, DateTime release) =>
        new(
            showId: _fixture.CreateSpotifyId(),
            episodeId: episodeId,
            showName: _fixture.CreateTitle(),
            showDescription: _fixture.CreateTitle(),
            publisher: _fixture.CreateTitle(),
            episodeTitle: _fixture.CreateTitle(),
            episodeDescription: _fixture.CreateTitle(),
            release: release,
            duration: _fixture.CreateDuration(),
            url: url,
            @explicit: false,
            image: null);
}
