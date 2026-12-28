using System.Text.Json;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.ContentPublisher.Publishers;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.ContentPublisher.Tests.BusinessRules;

public class HomepageYearOnlyReleaseRules
{
    private readonly AutoMocker _mocker = new();

    private async Task<string> HomepageRowOfReport(CatalogueRelease release, DateTime since, DateTime until)
    {
        var organisation = new NewsOrganisation("Synthetic title") { Id = Guid.NewGuid() };
        var report = new NewsReport("Synthetic title") { Id = Guid.NewGuid(), Release = release };
        report.SetNewsOrganisationProperties(organisation);

        _mocker.GetMock<INewsReportRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<System.Linq.Expressions.Expression<Func<NewsReport, bool>>>()))
            .Returns(new[] { report }.ToAsyncEnumerable());
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<System.Linq.Expressions.Expression<Func<RedditPodcastPoster.Models.TvShows.TvShowEpisode, bool>>>()))
            .Returns(AsyncEnumerable.Empty<RedditPodcastPoster.Models.TvShows.TvShowEpisode>());
        _mocker.GetMock<IFilmRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<System.Linq.Expressions.Expression<Func<RedditPodcastPoster.Models.Films.Film, bool>>>()))
            .Returns(AsyncEnumerable.Empty<RedditPodcastPoster.Models.Films.Film>());
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(r => r.GetNewsOrganisation(organisation.Id))
            .ReturnsAsync(organisation);

        var item = (await _mocker.CreateInstance<HomepageCataloguePlayables>()
                .GetRecent(since, until, CancellationToken.None))
            .Single(x => x.Id == report.Id);
        return JsonSerializer.Serialize(HomepagePublisher.ToRecentEpisode(HomepagePublisher.ToPodcastResult(item)));
    }

    [Fact(DisplayName =
        "A homepage row of a news report dated only by year carries releaseYearOnly true, so the site shows the year " +
        "and not 1 January (#2024).")]
    public async Task year_only_report_row_is_marked()
    {
        // Arrange
        var year = DateTime.UtcNow.AddDays(-1).Year;

        // Act
        var json = await HomepageRowOfReport(
            CatalogueRelease.FromYear(year),
            new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(year, 12, 31, 0, 0, 0, DateTimeKind.Utc));

        // Assert
        json.Should().Contain("\"releaseYearOnly\":true");
    }

    [Fact(DisplayName = "A homepage row of a news report with a full date has no releaseYearOnly member (#2024).")]
    public async Task dated_report_row_has_no_marker()
    {
        // Arrange
        var day = DateTime.UtcNow.AddDays(-2).Date;

        // Act
        var json = await HomepageRowOfReport(
            CatalogueRelease.FromDate(DateOnly.FromDateTime(day)),
            DateTime.UtcNow.AddDays(-7),
            DateTime.UtcNow);

        // Assert
        json.Should().NotContain("releaseYearOnly");
    }
}
