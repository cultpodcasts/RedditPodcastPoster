using Api.Dtos;
using Api.Handlers;
using Api.Handlers.Discovery;
using Api.Models;
using FluentAssertions;
using Microsoft.Azure.Functions.Worker.Http;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.UrlSubmission.Services;
using Xunit;

namespace FunctionHost.Tests.Api.Handlers;

/// <summary>#2058: the film search on the discovery review screen is a query pre-filled from the result.</summary>
public class DiscoveryFilmCandidatesHandlerRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly DiscoveryResult _result;
    private object? _body;

    public DiscoveryFilmCandidatesHandlerRules()
    {
        _result = new DiscoveryResult
        {
            Id = _fixture.CreateGuid(), EpisodeName = "Manic", Length = TimeSpan.FromMinutes(90)
        };
        _mocker.GetMock<IDiscoveryResultsRepository>()
            .Setup(x => x.GetAllUnprocessed())
            .Returns(() => new[]
            {
                new DiscoveryResultsDocument(DomainTestFixture.UtcDateDaysAgo(1), [_result]) {SearchSince = "1:00:00"}
            }.ToAsyncEnumerable());
        _mocker.GetMock<IFilmRepository>()
            .Setup(x => x.GetAll())
            .Returns(() => Enumerable.Range(1, 12)
                .Select(x => new Film($"Manic Part{x}") {Length = TimeSpan.FromMinutes(90)})
                .ToAsyncEnumerable());
        _mocker.GetMock<IHandlerContext>()
            .Setup(x => x.Ok(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .Callback((object body, CancellationToken _) => _body = body)
            .ReturnsAsync((HttpResponseData) null!);
    }

    private void OnFilmPodcast(bool carriesFilms) =>
        _mocker.GetMock<IDiscoveryKindSuggester>()
            .Setup(x => x.IsOnFilmPodcastAsync(_result, It.IsAny<CancellationToken>()))
            .ReturnsAsync(carriesFilms);

    private Task<HttpResponseData> Get(Guid resultId) =>
        _mocker.CreateInstance<GetDiscoveryFilmCandidatesHandler>().Handle(
            _mocker.Get<IHandlerContext>(),
            new DiscoveryFilmCandidatesQuery(resultId),
            CancellationToken.None);

    [Fact(DisplayName =
        "On a film podcast's result with nothing typed, the result's title is searched and the best ten are returned.")]
    public async Task film_podcast_result_is_searched_by_its_title()
    {
        // Arrange
        OnFilmPodcast(true);

        // Act
        await Get(_result.Id);

        // Assert
        var response = _body.Should().BeOfType<FilmCandidatesResponse>().Subject;
        response.CarriesFilms.Should().BeTrue();
        response.Query.Should().Be("Manic");
        response.Total.Should().Be(12);
        response.Films.Should().HaveCount(10);
    }

    [Fact(DisplayName =
        "A result that is not on a film podcast is not searched unless the curator types something, and says so.")]
    public async Task other_results_are_not_searched_by_themselves()
    {
        // Arrange
        OnFilmPodcast(false);

        // Act
        await Get(_result.Id);

        // Assert
        var response = _body.Should().BeOfType<FilmCandidatesResponse>().Subject;
        response.CarriesFilms.Should().BeFalse();
        response.Films.Should().BeEmpty();
        _mocker.GetMock<IFilmRepository>().Verify(x => x.GetAll(), Times.Never);
    }

    [Fact(DisplayName = "A typed name is searched whether or not the result is on a film podcast.")]
    public async Task typed_text_is_always_searched()
    {
        // Arrange
        OnFilmPodcast(false);
        _mocker.GetMock<IHandlerContext>().Setup(x => x.Query("q")).Returns("Part7");

        // Act
        await Get(_result.Id);

        // Assert
        var response = _body.Should().BeOfType<FilmCandidatesResponse>().Subject;
        response.Films.Should().ContainSingle().Which.Name.Should().Be("Manic Part7");
    }

    [Fact(DisplayName = "A result that is no longer in the queue is not found, and no films are read.")]
    public async Task unknown_result_is_not_found()
    {
        // Arrange
        var unknownResult = _fixture.CreateGuid();

        // Act
        await Get(unknownResult);

        // Assert
        _mocker.GetMock<IHandlerContext>()
            .Verify(x => x.NotFound(It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Once);
        _mocker.GetMock<IFilmRepository>().Verify(x => x.GetAll(), Times.Never);
    }
}
