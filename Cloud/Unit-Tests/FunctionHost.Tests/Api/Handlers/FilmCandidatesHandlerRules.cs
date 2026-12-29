using System.Net;
using Api.Dtos;
using Api.Handlers;
using Api.Handlers.Films;
using Api.Models;
using FluentAssertions;
using Microsoft.Azure.Functions.Worker.Http;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using Xunit;

namespace FunctionHost.Tests.Api.Handlers;

/// <summary>#2058: the film search for one episode is a query pre-filled from the episode.</summary>
public class FilmCandidatesHandlerRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly Episode _episode;
    private object? _body;

    public FilmCandidatesHandlerRules()
    {
        _episode = _fixture.Create<Episode>();
        _episode.Title = "Manic";
        _episode.Length = TimeSpan.FromMinutes(90);
        _mocker.GetMock<IEpisodeRepository>()
            .Setup(x => x.GetEpisode(_episode.PodcastId, _episode.Id))
            .ReturnsAsync(_episode);
        _mocker.GetMock<IFilmRepository>()
            .Setup(x => x.GetAll())
            .Returns(() => Enumerable.Range(1, 12)
                .Select(x => new Film($"Manic Part{x}") { Length = TimeSpan.FromMinutes(90) })
                .ToAsyncEnumerable());
        _mocker.GetMock<IHandlerContext>()
            .Setup(x => x.Ok(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .Callback((object body, CancellationToken _) => _body = body)
            .ReturnsAsync((HttpResponseData)null!);
    }

    private Task<HttpResponseData> Get(Guid episodeId) =>
        _mocker.CreateInstance<GetFilmCandidatesHandler>().Handle(
            _mocker.Get<IHandlerContext>(),
            new FilmCandidatesQuery(_episode.PodcastId, episodeId),
            CancellationToken.None);

    [Fact(DisplayName =
        "With nothing typed, the episode's title is searched, the best ten are returned and all are counted.")]
    public async Task episode_title_is_searched_and_the_best_few_returned()
    {
        // Act
        await Get(_episode.Id);

        // Assert
        var response = _body.Should().BeOfType<FilmCandidatesResponse>().Subject;
        response.Query.Should().Be("Manic");
        response.Total.Should().Be(12);
        response.Films.Should().HaveCount(GetFilmCandidatesHandler.DefaultLimit);
    }

    [Fact(DisplayName = "The curator can type another name and ask to see all the results.")]
    public async Task typed_text_and_limit_are_used()
    {
        // Arrange
        _mocker.GetMock<IHandlerContext>().Setup(x => x.Query("q")).Returns("Part7");
        _mocker.GetMock<IHandlerContext>().Setup(x => x.Query("limit")).Returns("50");

        // Act
        await Get(_episode.Id);

        // Assert
        var response = _body.Should().BeOfType<FilmCandidatesResponse>().Subject;
        response.Query.Should().Be("Part7");
        response.Films.Should().ContainSingle().Which.Name.Should().Be("Manic Part7");
    }

    [Fact(DisplayName = "An episode that does not exist is not found, and no films are read.")]
    public async Task missing_episode_is_not_found()
    {
        // Arrange
        var unknownEpisode = _fixture.CreateGuid();

        // Act
        await Get(unknownEpisode);

        // Assert
        _mocker.GetMock<IHandlerContext>()
            .Verify(x => x.NotFound(It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Once);
        _mocker.GetMock<IFilmRepository>().Verify(x => x.GetAll(), Times.Never);
    }

    [Theory(DisplayName = "The film search says whether the curator already answered 'keep as podcast' (#2195).")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task response_carries_the_answer(bool kept)
    {
        // Arrange
        _episode.KeepAsPodcast = kept;

        // Act
        await Get(_episode.Id);

        // Assert
        _body.Should().BeOfType<FilmCandidatesResponse>().Which.KeepAsPodcast.Should().Be(kept);
    }
}
