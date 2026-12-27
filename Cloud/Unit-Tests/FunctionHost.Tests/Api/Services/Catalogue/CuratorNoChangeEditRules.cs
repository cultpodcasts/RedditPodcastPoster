using System.Linq.Expressions;
using System.Text.Json;
using Api.Dtos.Extensions;
using Api.Models;
using Api.Resolvers;
using Api.Services.Catalogue;
using Api.Services.Episodes;
using Api.Services.Films;
using Api.Services.News;
using Api.Services.TvShows;
using Azure.Search.Documents;
using FluentAssertions;
using FunctionHost.Tests.Api.Services.Films;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.EntitySearchIndexer.Models;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Episodes.Curation;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Search.Models;
using Xunit;

namespace FunctionHost.Tests.Api.Services.Catalogue;

/// <summary>A curator edit that changes nothing says so (#1937 D10), for each kind of playable.</summary>
public class CuratorNoChangeEditRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly SearchCleanupMock _search = new();

    private const string Rule =
        "An edit that sends the value already held is reported as no change, and a different value is not.";

    [Theory(DisplayName = Rule)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task episode(bool same)
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisode(podcast);
        _mocker.Use(new EpisodeChangeApplier(NullLogger<EpisodeChangeApplier>.Instance));
        _mocker.Use(_search.Cleanup);
        _mocker.Use(NullLogger<EpisodeUpdateService>.Instance);
        _mocker.GetMock<IPodcastEpisodeResolver>()
            .Setup(r => r.ResolvePodcast(It.IsAny<PodcastEpisodeResolverRequest>(), It.IsAny<string>()))
            .ReturnsAsync(new PodcastEpisodeResolverResponse(episode, podcast, PodcastEpisodeResolveState.Resolved));
        _mocker.GetMock<IEpisodeSearchIndexerService>()
            .Setup(s => s.IndexEpisode(podcast, episode, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntitySearchIndexerResponse {IndexerState = IndexerState.Executed});
        var change = new EpisodeChangeRequest {Title = same ? episode.Title : _fixture.CreateTitle()};

        // Act
        var result = await _mocker.CreateInstance<EpisodeUpdateService>().UpdateAsync(
            new EpisodeChangeRequestWrapper(episode.PodcastId, episode.Id, change), CancellationToken.None);

        // Assert
        result.Status.Should().Be(EpisodeUpdateStatus.Accepted);
        result.Outcome!.NoChange.Should().Be(same);
    }

    [Theory(DisplayName = Rule)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task tv_episode(bool same)
    {
        // Arrange
        var episode = new TvShowEpisode(_fixture.CreateTitle()) {Id = _fixture.CreateGuid()};
        _mocker.Use(NullLogger<TvShowEpisodeService>.Instance);
        _mocker.Use(_search.Cleanup);
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(r => r.GetBy(It.IsAny<Expression<Func<TvShowEpisode, bool>>>()))
            .ReturnsAsync(episode);
        var change = new TvShowEpisodeChangeRequest {Title = same ? episode.Title : _fixture.CreateTitle()};

        // Act
        var result = await _mocker.CreateInstance<TvShowEpisodeService>().UpdateAsync(
            new TvShowEpisodeChangeRequestWrapper(episode.Id, change), CancellationToken.None);

        // Assert
        result.Status.Should().Be(TvShowEpisodeUpdateStatus.Accepted);
        result.Outcome!.NoChange.Should().Be(same);
    }

    [Theory(DisplayName = Rule)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task news_report(bool same)
    {
        // Arrange
        var report = new NewsReport(_fixture.CreateTitle()) {Id = _fixture.CreateGuid()};
        _mocker.Use(NullLogger<NewsReportService>.Instance);
        _mocker.Use(_search.Cleanup);
        _mocker.GetMock<INewsReportRepository>()
            .Setup(r => r.GetBy(It.IsAny<Expression<Func<NewsReport, bool>>>()))
            .ReturnsAsync(report);
        var change = new NewsReportChangeRequest {Title = same ? report.Title : _fixture.CreateTitle()};

        // Act
        var result = await _mocker.CreateInstance<NewsReportService>().UpdateAsync(
            new NewsReportChangeRequestWrapper(report.Id, change), CancellationToken.None);

        // Assert
        result.Status.Should().Be(NewsReportUpdateStatus.Accepted);
        result.Outcome!.NoChange.Should().Be(same);
    }

    [Theory(DisplayName = Rule)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task film(bool same)
    {
        // Arrange
        var film = new Film(_fixture.CreateTitle()) {Id = _fixture.CreateGuid(), Description = _fixture.CreateTitle()};
        _mocker.GetMock<IFilmRepository>().ReplaceThroughSave();
        _mocker.GetMock<IFilmRepository>().Setup(r => r.GetFilm(film.Id)).ReturnsAsync(film);
        _mocker.Use(NullLogger<FilmService>.Instance);
        _mocker.Use(_search.Cleanup);
        var change = new FilmChangeRequest {Description = same ? film.Description : _fixture.CreateTitle()};

        // Act
        var result = await _mocker.CreateInstance<FilmService>().UpdateAsync(
            new FilmChangeRequestWrapper(film.Id, change), CancellationToken.None);

        // Assert
        result.Status.Should().Be(FilmUpdateStatus.Accepted);
        result.Outcome!.NoChange.Should().Be(same);
    }

    [Fact(DisplayName = "An edit that removed a post is a change, although no other field moved.")]
    public void removed_post_is_a_change()
    {
        // Arrange
        var outcome = new EpisodeUpdateOutcome {TweetDeleted = true};

        // Act
        outcome.RecordUnchanged(true);

        // Assert
        outcome.NoChange.Should().BeFalse();
    }

    [Theory(DisplayName =
        "The answer carries noChange only when nothing changed, so a real edit answers exactly as before.")]
    [InlineData(true)]
    [InlineData(false)]
    public void answer_carries_no_change_only_when_true(bool unchanged)
    {
        // Arrange
        var outcome = new EpisodeUpdateOutcome();
        outcome.RecordUnchanged(unchanged);

        // Act
        var json = JsonSerializer.Serialize(outcome.ToDto());

        // Assert
        json.Contains("\"noChange\":true").Should().Be(unchanged);
        json.Contains("noChange").Should().Be(unchanged);
    }
}
