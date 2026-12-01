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
        var sibling = _fixture.CreateStoredEpisodeWithYouTubeOnly(
            _podcast, DomainTestFixture.UtcToday, TimeSpan.FromMinutes(45), _fixture.CreateTitle());
        EpisodeServicePresence.SetYouTubeIdentity(sibling, youTubeId);
        var spotifyId = _fixture.CreateSpotifyId();
        var spotifyTitle = _fixture.CreateTitle();
        var spotify = new CategorisedSpotifyItem(
            _fixture.CreateSpotifyId(), spotifyId, _podcast.Name, string.Empty, string.Empty, spotifyTitle,
            string.Empty, DomainTestFixture.UtcToday, TimeSpan.FromMinutes(45),
            _fixture.DefaultSpotifyUrl(spotifyId), false, null);
        var youTube = new CategorisedYouTubeItem(
            _fixture.CreateYouTubeChannelId(), youTubeId, _podcast.Name, string.Empty, string.Empty,
            _fixture.CreateTitle(), string.Empty, DomainTestFixture.UtcToday, TimeSpan.FromMinutes(45),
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
}
