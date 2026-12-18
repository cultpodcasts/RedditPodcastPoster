using Api.Models;
using Api.Services.Catalogue;
using Api.Services.Films;
using Api.Services.News;
using Api.Services.People;
using Api.Services.Podcasts;
using Api.Services.TvShows;
using FunctionHost.Tests.Api.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.People;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using Xunit;

namespace FunctionHost.Tests.Api.Services.Catalogue;

/// <summary>#1897: the server rejects a bare no-dot Bluesky name (and a bad Twitter name) on every write route, whatever the UI did.</summary>
public class SocialHandleRouteRejectionRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly SearchCleanupMock _search = new();

    public SocialHandleRouteRejectionRules()
    {
        _mocker.Use(NullLogger<NewsOrganisationService>.Instance);
        _mocker.Use(NullLogger<NewsShowService>.Instance);
        _mocker.Use(NullLogger<TvShowService>.Instance);
        _mocker.Use(NullLogger<FilmService>.Instance);
        _mocker.Use(NullLogger<PodcastUpdateService>.Instance);
        _mocker.Use(NullLogger<CataloguePlayableSearchSync>.Instance);
        _mocker.Use(_search.Cleanup);
        _mocker.Use(_search.Client.Object);
        _mocker.Use<IParentIndexingLockStore>(
            new RedditPodcastPoster.Episodes.TestSupport.Fakes.InMemoryParentIndexingLockStore());
        _mocker.Use<TimeProvider>(TimeProvider.System);
        _mocker.Use(_mocker.CreateInstance<CataloguePlayableSearchSync>());
    }

    [Fact(DisplayName = "Podcast PATCH rejects a bare no-dot Bluesky handle with a 400 naming blueskyHandle")]
    public async Task podcast_patch_rejects_bare_bluesky_name()
    {
        // Arrange
        var sut = _mocker.CreateInstance<PodcastUpdateService>();

        // Act
        var result = await sut.UpdateAsync(
            new PodcastChangeRequestWrapper(_fixture.CreateGuid(), new PodcastChangeRequest { BlueskyHandle = "thestar" }),
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(PodcastUpdateStatus.BadRequest);
        result.Error.Should().Contain("blueskyHandle");
    }

    [Fact(DisplayName = "Person PATCH rejects a bare no-dot Bluesky handle with a 400 naming blueskyHandle")]
    public async Task person_patch_rejects_bare_bluesky_name()
    {
        // Arrange
        var id = _fixture.CreateGuid();
        _mocker.GetMock<IPersonRepository>()
            .Setup(x => x.GetBy(It.IsAny<System.Linq.Expressions.Expression<Func<Person, bool>>>()))
            .ReturnsAsync(new Person("Jane Doe") { Id = id });
        var sut = _mocker.CreateInstance<PersonUpdateService>();

        // Act
        var result = await sut.UpdateAsync(
            new PersonChangeRequestWrapper(id, new PersonChangeRequest { BlueskyHandle = "thestar" }),
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(PersonUpdateStatus.BadRequest);
        result.Message.Should().Contain("blueskyHandle");
    }

    [Fact(DisplayName = "Person create rejects a bare no-dot Bluesky handle with a 400 naming blueskyHandle")]
    public async Task person_create_rejects_bare_bluesky_name()
    {
        // Arrange
        var sut = _mocker.CreateInstance<PersonCreateService>();

        // Act
        var result = await sut.CreateAsync(
            new PersonChangeRequest { Name = "Jane Doe", BlueskyHandle = "thestar" },
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(PersonCreateStatus.BadRequest);
        result.Message.Should().Contain("blueskyHandle");
    }

    [Fact(DisplayName = "News organisation PATCH rejects a bare no-dot Bluesky handle with a 400 naming blueskyHandle")]
    public async Task news_organisation_patch_rejects_bare_bluesky_name()
    {
        // Arrange
        var id = _fixture.CreateGuid();
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(x => x.GetNewsOrganisation(id)).ReturnsAsync(new NewsOrganisation("The Star") { Id = id });
        var sut = _mocker.CreateInstance<NewsOrganisationService>();

        // Act
        var result = await sut.UpdateAsync(
            new NewsOrganisationChangeRequestWrapper(id, new NewsOrganisationChangeRequest { BlueskyHandle = "thestar" }),
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(NewsOrganisationUpdateStatus.BadRequest);
        result.Message.Should().Contain("blueskyHandle");
    }

    [Fact(DisplayName = "News show PATCH rejects a bare no-dot Bluesky handle with a 400 naming blueskyHandle")]
    public async Task news_show_patch_rejects_bare_bluesky_name()
    {
        // Arrange
        var id = _fixture.CreateGuid();
        _mocker.GetMock<INewsShowRepository>()
            .Setup(x => x.GetNewsShow(id)).ReturnsAsync(new NewsShow("A Show") { Id = id });
        var sut = _mocker.CreateInstance<NewsShowService>();

        // Act
        var result = await sut.UpdateAsync(
            new NewsShowChangeRequestWrapper(id, new NewsShowChangeRequest { BlueskyHandle = "thestar" }),
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(NewsShowUpdateStatus.BadRequest);
        result.Message.Should().Contain("blueskyHandle");
    }

    [Fact(DisplayName = "TV show PATCH rejects a bare no-dot Bluesky handle with a 400 naming blueskyHandle")]
    public async Task tv_show_patch_rejects_bare_bluesky_name()
    {
        // Arrange
        var id = _fixture.CreateGuid();
        _mocker.GetMock<ITvShowRepository>()
            .Setup(x => x.GetTvShow(id)).ReturnsAsync(new TvShow("A Show") { Id = id });
        var sut = _mocker.CreateInstance<TvShowService>();

        // Act
        var result = await sut.UpdateAsync(
            new TvShowChangeRequestWrapper(id, new TvShowChangeRequest { BlueskyHandle = "thestar" }),
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(TvShowUpdateStatus.BadRequest);
        result.Message.Should().Contain("blueskyHandle");
    }

    [Fact(DisplayName = "Film PATCH rejects an invalid Twitter handle with a 400 naming the handle")]
    public async Task film_patch_rejects_invalid_twitter_name()
    {
        // Arrange
        var id = _fixture.CreateGuid();
        _mocker.GetMock<IFilmRepository>()
            .Setup(x => x.GetFilm(id)).ReturnsAsync(new Film("A Film") { Id = id });
        var sut = _mocker.CreateInstance<FilmService>();

        // Act
        var result = await sut.UpdateAsync(
            new FilmChangeRequestWrapper(id, new FilmChangeRequest { TwitterHandle = "not-valid!" }),
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(FilmUpdateStatus.BadRequest);
        result.Message.Should().Contain("not-valid!");
    }
}
