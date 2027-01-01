using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Configuration.Options;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Enrichers;
using RedditPodcastPoster.UrlSubmission.Factories;
using RedditPodcastPoster.UrlSubmission.Models;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>
/// #1637: CreateEpisode must not stamp a YouTube id another episode on the podcast already holds.
/// </summary>
public class EpisodeFactoryYouTubeUniquenessRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly Podcast _podcast;

    public EpisodeFactoryYouTubeUniquenessRules()
    {
        _podcast = _fixture.CreatePodcast();
        _mocker.Use(Options.Create(new PostingCriteria
        {
            MinimumDuration = TimeSpan.FromMinutes(1),
            TweetDays = 2,
            RedditDays = 2,
            BlueSkyDays = 2,
            CategoriserDays = 2
        }));
        _mocker.Use<ILogger<EpisodeFactory>>(NullLogger<EpisodeFactory>.Instance);
        _mocker.GetMock<IDescriptionHelper>()
            .Setup(x => x.EnrichMissingDescription(It.IsAny<CategorisedItem>()))
            .Returns(string.Empty);
    }

    private EpisodeFactory Sut => _mocker.CreateInstance<EpisodeFactory>();

    [Fact(DisplayName =
        "When CreateEpisode would stamp a YouTube id already held by a sibling on the same podcast, " +
        "the new episode keeps Spotify only, because two catalogue rows must not share one YouTube id (#1637).")]
    public void create_episode_skips_youtube_id_held_by_sibling()
    {
        // Arrange
        var youTubeId = _fixture.CreateYouTubeId();
        var length = _fixture.CreateDuration();
        var sibling = _fixture.CreateStoredEpisodeWithYouTubeOnly(
            _podcast, DomainTestFixture.UtcToday, length, _fixture.CreateTitle());
        EpisodeServicePresence.SetYouTubeIdentity(sibling, youTubeId);
        var spotifyId = _fixture.CreateSpotifyId();
        var spotifyTitle = _fixture.CreateTitle();
        var spotify = new CategorisedSpotifyItem(
            _fixture.CreateSpotifyId(), spotifyId, _podcast.Name, string.Empty, string.Empty, spotifyTitle,
            string.Empty, DomainTestFixture.UtcToday, length,
            _fixture.DefaultSpotifyUrl(spotifyId), false, null);
        var youTube = new CategorisedYouTubeItem(
            _fixture.CreateYouTubeChannelId(), youTubeId, _podcast.Name, string.Empty, string.Empty,
            _fixture.CreateTitle(), string.Empty, DomainTestFixture.UtcToday, length,
            _fixture.DefaultYouTubeUrl(youTubeId), false, null, null);
        var item = new CategorisedItem(
            _podcast, [sibling], null, spotify, null, youTube, null, Service.Spotify);

        // Act
        var created = Sut.CreateEpisode(item);

        // Assert
        EpisodeServicePresence.SpotifyEpisodeId(created).Should().Be(spotifyId);
        EpisodeServicePresence.YouTubeEpisodeId(created).Should().BeNullOrEmpty();
        EpisodeServicePresence.HasUrl(created, ServiceKeys.YouTube).Should().BeFalse();
    }

    [Fact(DisplayName =
        "When CreateEpisode would stamp a Spotify or Apple id already held by a sibling on the same podcast, " +
        "the new episode keeps YouTube only, because two catalogue rows must not share one catalogue id (#2337).")]
    public void create_episode_skips_spotify_and_apple_ids_held_by_sibling()
    {
        // Arrange
        var length = _fixture.CreateDuration();
        var sibling = _fixture.CreateStoredEpisodeWithSpotifyOnly(
            _podcast, DomainTestFixture.UtcToday, length, _fixture.CreateTitle());
        var appleId = _fixture.CreateAppleId();
        EpisodeServicePresence.SetAppleIdentity(sibling, appleId);
        var spotifyId = EpisodeServicePresence.SpotifyEpisodeId(sibling)!;
        var youTubeId = _fixture.CreateYouTubeId();
        var spotify = new CategorisedSpotifyItem(
            _fixture.CreateSpotifyId(), spotifyId, _podcast.Name, string.Empty, string.Empty,
            _fixture.CreateTitle(), string.Empty, DomainTestFixture.UtcToday, length,
            _fixture.DefaultSpotifyUrl(spotifyId), false, null);
        var apple = new CategorisedAppleItem(
            _fixture.CreateAppleId(), appleId, _podcast.Name, string.Empty, string.Empty, _fixture.CreateTitle(),
            string.Empty, DomainTestFixture.UtcToday, length, _fixture.DefaultAppleUrl(appleId), false, null);
        var youTube = new CategorisedYouTubeItem(
            _fixture.CreateYouTubeChannelId(), youTubeId, _podcast.Name, string.Empty, string.Empty,
            _fixture.CreateTitle(), string.Empty, DomainTestFixture.UtcToday, length,
            _fixture.DefaultYouTubeUrl(youTubeId), false, null, null);
        var item = new CategorisedItem(
            _podcast, [sibling], null, spotify, apple, youTube, null, Service.YouTube);

        // Act
        var created = Sut.CreateEpisode(item);

        // Assert
        EpisodeServicePresence.YouTubeEpisodeId(created).Should().Be(youTubeId);
        EpisodeServicePresence.SpotifyEpisodeId(created).Should().BeNullOrEmpty();
        EpisodeServicePresence.HasUrl(created, ServiceKeys.Spotify).Should().BeFalse();
        EpisodeServicePresence.AppleEpisodeId(created).Should().BeNull();
        EpisodeServicePresence.HasUrl(created, ServiceKeys.Apple).Should().BeFalse();
    }
}
