using System.Linq.Expressions;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.EpisodeLookup;
using RedditPodcastPoster.EpisodeLookup.Existence;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RemovedContentReport;
using RemovedContentReport.Detection;
using Xunit;

namespace RemovedContentReport.Tests.BusinessRules;

/// <summary>#1935: a held Spotify or Apple episode is asked after, opt-in, capped, and never on a guess.</summary>
public class RemovedContentAudioExistenceRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly Podcast _podcast;
    private readonly List<Episode> _episodes = [];
    private readonly HashSet<string> _availableVideos = [];

    public RemovedContentAudioExistenceRules()
    {
        _podcast = new Podcast { Id = _fixture.CreateGuid(), Name = _fixture.CreateTitle() };
        _mocker.GetMock<IPodcastRepository>().Setup(r => r.GetPodcast(_podcast.Id)).ReturnsAsync(_podcast);
        _mocker.GetMock<IEpisodeRepository>()
            .Setup(r => r.GetByPodcastId(_podcast.Id, It.IsAny<Expression<Func<Episode, bool>>>()))
            .Returns((Guid _, Expression<Func<Episode, bool>> where) =>
                _episodes.Where(where.Compile()).ToAsyncEnumerable());
        _mocker.GetMock<IYouTubeVideoStatusReader>()
            .Setup(r => r.ReadAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IEnumerable<string> ids, int _, CancellationToken _) => new YouTubeStatusReadResult(
                ids.Distinct().ToDictionary(id => id, id => new YouTubeUploadSignal(
                    id,
                    _availableVideos.Contains(id) ? YouTubeUploadState.Available : YouTubeUploadState.NotReturned)),
                Calls: 1, QuotaUnits: 1, QuotaExhausted: false, BudgetReached: false));
        GivenAnswer(CataloguePlatforms.Spotify, CatalogueExistence.NotFound);
        GivenAnswer(CataloguePlatforms.Apple, CatalogueExistence.NotFound);
    }

    private void GivenAnswer(string platform, CatalogueExistence state) =>
        _mocker.GetMock<ICatalogueExistenceCheck>()
            .Setup(x => x.Check(platform, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CatalogueExistenceResult(state));

    private Episode GivenEpisode(bool spotify = false, bool apple = false, int daysAgo = 10)
    {
        var episode = new Episode
        {
            Id = _fixture.CreateGuid(),
            Title = _fixture.CreateTitle(),
            ReleaseUtc = DomainTestFixture.UtcDaysAgo(daysAgo),
            YouTubeId = _fixture.CreateYouTubeId(),
            SpotifyId = spotify ? _fixture.CreateSpotifyId() : string.Empty,
            AppleId = apple ? _fixture.CreateAppleId() : null
        };
        _episodes.Add(episode);
        return episode;
    }

    private RemovedContentReportRequest Request(bool spotify = true, bool apple = true) => new()
    {
        PodcastId = _podcast.Id, CheckSpotify = spotify, CheckApple = apple, SkipThumbnails = true
    };

    private async Task<string> Run(RemovedContentReportRequest request)
    {
        var output = new StringWriter();
        await _mocker.CreateInstance<RemovedContentReportProcessor>().Run(request, output);
        return output.ToString();
    }

    private void VerifyChecks(string platform, Times times) =>
        _mocker.GetMock<ICatalogueExistenceCheck>().Verify(
            x => x.Check(platform, It.IsAny<string>(), It.IsAny<CancellationToken>()), times);

    [Fact(DisplayName =
        "Without the opt-in flags nothing is asked of Spotify or Apple, because the report must run without their " +
        "credentials.")]
    public async Task no_flags_no_calls()
    {
        // Arrange
        GivenEpisode(spotify: true, apple: true);

        // Act
        var report = await Run(Request(spotify: false, apple: false));

        // Assert
        report.Should().Contain("PartiallyUnavailable 1");
        _mocker.GetMock<ICatalogueExistenceCheck>().Invocations.Should().BeEmpty();
    }

    [Fact(DisplayName = "An episode gone from YouTube, Spotify and Apple is likely removed.")]
    public async Task gone_everywhere_is_likely_removed()
    {
        // Arrange
        var episode = GivenEpisode(spotify: true, apple: true);

        var spotifyId = episode.SpotifyId;
        var appleId = episode.AppleId!.Value.ToString();

        // Act
        var report = await Run(Request());

        // Assert
        report.Should().Contain("LikelyRemoved 1");
        _mocker.GetMock<ICatalogueExistenceCheck>().Verify(x => x.Check(
            CataloguePlatforms.Spotify, spotifyId, It.IsAny<CancellationToken>()), Times.Once);
        _mocker.GetMock<ICatalogueExistenceCheck>().Verify(x => x.Check(
            CataloguePlatforms.Apple, appleId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory(DisplayName = "Found on Spotify means available; a failed check means unknown, never removed.")]
    [InlineData(CatalogueExistence.Found, "Available 1")]
    [InlineData(CatalogueExistence.Error, "Unknown 1")]
    [InlineData(CatalogueExistence.RateLimited, "Unknown 1")]
    public async Task spotify_answer_decides(CatalogueExistence state, string expected)
    {
        // Arrange
        GivenEpisode(spotify: true);
        GivenAnswer(CataloguePlatforms.Spotify, state);

        // Act
        var report = await Run(Request());

        // Assert
        report.Should().Contain(expected);
    }

    [Fact(DisplayName = "An episode still on YouTube is not asked after, because it is already available.")]
    public async Task available_on_youtube_costs_no_calls()
    {
        // Arrange
        var episode = GivenEpisode(spotify: true, apple: true);
        _availableVideos.Add(episode.YouTubeId);

        // Act
        await Run(Request());

        // Assert
        _mocker.GetMock<ICatalogueExistenceCheck>().Invocations.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Checks stop at each platform's cap, newest first, and the rest are unchecked, so a run's calls are bounded.")]
    public async Task caps_bound_the_calls()
    {
        // Arrange
        GivenEpisode(spotify: true, apple: true, daysAgo: 30);
        var newestSpotifyId = GivenEpisode(spotify: true, apple: true, daysAgo: 1).SpotifyId;
        GivenEpisode(spotify: true, apple: true, daysAgo: 60);
        var request = Request();
        request.MaxSpotifyChecks = 1;
        request.MaxAppleChecks = 2;

        // Act
        var report = await Run(request);

        // Assert
        VerifyChecks(CataloguePlatforms.Spotify, Times.Once());
        VerifyChecks(CataloguePlatforms.Apple, Times.Exactly(2));
        _mocker.GetMock<ICatalogueExistenceCheck>().Verify(x => x.Check(
            CataloguePlatforms.Spotify, newestSpotifyId, It.IsAny<CancellationToken>()), Times.Once);
        report.Should().Contain("LikelyRemoved 1").And.Contain("PartiallyUnavailable 2");
    }

    [Theory(DisplayName =
        "A rate limit stops a platform's checks at once, and three failures in a row stop them, because asking on " +
        "learns nothing.")]
    [InlineData(CatalogueExistence.RateLimited, 1)]
    [InlineData(CatalogueExistence.Error, 3)]
    public async Task platform_stops_after_refusals(CatalogueExistence state, int calls)
    {
        // Arrange
        for (var i = 0; i < 5; i++)
        {
            GivenEpisode(spotify: true);
        }

        GivenAnswer(CataloguePlatforms.Spotify, state);

        // Act
        await Run(Request());

        // Assert
        VerifyChecks(CataloguePlatforms.Spotify, Times.Exactly(calls));
    }

    [Fact(DisplayName = "A catalogue item's Spotify link is checked by the episode id in the link.")]
    public async Task catalogue_link_is_checked_by_its_id()
    {
        // Arrange
        var show = new TvShow(_fixture.CreateTitle());
        var spotifyId = _fixture.CreateSpotifyId();
        _mocker.GetMock<ITvShowRepository>().Setup(r => r.GetTvShow(show.Id)).ReturnsAsync(show);
        _mocker.GetMock<ITvShowEpisodeRepository>().Setup(r => r.GetByTvShowId(show.Id)).Returns(new[]
        {
            new TvShowEpisode(_fixture.CreateTitle())
            {
                TvShowId = show.Id,
                Services = new Dictionary<string, ServiceLink>
                {
                    ["spotify"] = new() { Url = _fixture.DefaultSpotifyUrl(spotifyId) }
                }
            }
        }.ToAsyncEnumerable());

        // Act
        var report = await Run(new RemovedContentReportRequest
        {
            Type = "tv-show", Id = show.Id, CheckSpotify = true, SkipThumbnails = true
        });

        // Assert
        report.Should().Contain("LikelyRemoved 1");
        _mocker.GetMock<ICatalogueExistenceCheck>().Verify(x => x.Check(
            CataloguePlatforms.Spotify, spotifyId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "The report says why a platform's checks stopped early, so a run that gave up is not read as finished.")]
    public async Task a_stopped_platform_says_why()
    {
        // Arrange
        GivenEpisode(spotify: true);
        GivenEpisode(spotify: true);
        GivenAnswer(CataloguePlatforms.Spotify, CatalogueExistence.RateLimited);

        // Act
        var report = await Run(Request());

        // Assert
        report.Should().Contain("STOPPED: RATE LIMITED");
    }
}
