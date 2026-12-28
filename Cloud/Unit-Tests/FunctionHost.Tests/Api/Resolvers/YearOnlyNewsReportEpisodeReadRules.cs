using System.Linq.Expressions;
using System.Text.Json;
using Api.Dtos;
using Api.Dtos.Extensions;
using Api.Models;
using Api.Resolvers;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using Xunit;

namespace FunctionHost.Tests.Api.Resolvers;

public class YearOnlyNewsReportEpisodeReadRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    private async Task<PlayableKind> KindOfReport(CatalogueRelease release, bool underShow)
    {
        var organisation = new NewsOrganisation(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        var report = new NewsReport(_fixture.CreateTitle()) { Id = _fixture.CreateGuid(), Release = release };
        report.SetNewsOrganisationProperties(organisation);
        if (underShow)
        {
            report.SetNewsShowProperties(new NewsShow(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() });
        }

        _mocker.GetMock<INewsReportRepository>()
            .Setup(r => r.GetBy(It.IsAny<Expression<Func<NewsReport, bool>>>()))
            .ReturnsAsync(report);
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(r => r.GetNewsOrganisation(organisation.Id))
            .ReturnsAsync(organisation);
        var resolution = await _mocker.CreateInstance<CataloguePlayableResolver>()
            .Resolve(report.Id, CancellationToken.None);
        return PlayableKind.For(resolution!);
    }

    [Theory(DisplayName =
        "An episode GET of a news report dated only by year carries releaseYearOnly true in both the curator and the " +
        "public body, under a news show too, so a client shows the year and not 1 January (#2024).")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task year_only_report_is_marked(bool underShow)
    {
        // Arrange
        var kind = await KindOfReport(CatalogueRelease.FromYear(1979), underShow);

        // Act
        var curator = JsonSerializer.Serialize(new EpisodeDto().WithKind(kind));
        var publicBody = JsonSerializer.Serialize(new PublicEpisodeDto().WithKind(kind));

        // Assert
        curator.Should().Contain("\"releaseYearOnly\":true");
        publicBody.Should().Contain("\"releaseYearOnly\":true");
    }

    [Fact(DisplayName =
        "An episode GET of a film dated only by year carries releaseYearOnly true in both bodies, so a client shows " +
        "the year and not 1 January (#2131).")]
    public async Task year_only_film_is_marked()
    {
        // Arrange
        var film = new Film(_fixture.CreateTitle()) { Release = CatalogueRelease.FromYear(1979) };
        _mocker.GetMock<IFilmRepository>().Setup(r => r.GetFilm(film.Id)).ReturnsAsync(film);
        var resolution = await _mocker.CreateInstance<CataloguePlayableResolver>()
            .Resolve(film.Id, CancellationToken.None);
        var kind = PlayableKind.For(resolution!);

        // Act
        var curator = JsonSerializer.Serialize(new EpisodeDto().WithKind(kind));
        var publicBody = JsonSerializer.Serialize(new PublicEpisodeDto().WithKind(kind));

        // Assert
        curator.Should().Contain("\"releaseYearOnly\":true");
        publicBody.Should().Contain("\"releaseYearOnly\":true");
    }

    [Fact(DisplayName =
        "An episode GET of a news report with a full release date has no releaseYearOnly member, so its body keeps its " +
        "shape (#2024).")]
    public async Task dated_report_has_no_marker()
    {
        // Arrange
        var kind = await KindOfReport(CatalogueRelease.FromDate(new DateOnly(1979, 1, 1)), underShow: false);

        // Act
        var curator = JsonSerializer.Serialize(new EpisodeDto().WithKind(kind));

        // Assert
        curator.Should().NotContain("releaseYearOnly");
    }
}
