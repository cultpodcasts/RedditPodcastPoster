using System.Linq.Expressions;
using Api.Models;
using Api.Services.News;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using Xunit;

namespace FunctionHost.Tests.Api.Services.News;

/// <summary>cultpodcasts/Api#412 D2: the look-only trial run of clearing news reports' show.</summary>
public class NewsReportShowClearPreviewRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<NewsReport> _reports = [];
    private readonly List<NewsOrganisation> _organisations = [];
    private readonly List<Film> _films = [];

    public NewsReportShowClearPreviewRules()
    {
        _mocker.GetMock<INewsReportRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<NewsReport, bool>>>()))
            .Returns((Expression<Func<NewsReport, bool>> selector) =>
                _reports.Where(selector.Compile()).ToAsyncEnumerable());
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<TvShowEpisode, bool>>>()))
            .Returns(new List<TvShowEpisode>().ToAsyncEnumerable());
        _mocker.GetMock<IFilmRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<Film, bool>>>()))
            .Returns((Expression<Func<Film, bool>> selector) =>
                _films.Where(selector.Compile()).ToAsyncEnumerable());
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(r => r.GetNewsOrganisation(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) => _organisations.SingleOrDefault(item => item.Id == id));
    }

    private NewsReport SeedReport(Guid? showId)
    {
        var organisation = new NewsOrganisation(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        _organisations.Add(organisation);
        var report = new NewsReport(_fixture.CreateTitle())
        {
            Id = _fixture.CreateGuid(),
            NewsOrganisationId = organisation.Id,
            NewsShowId = showId,
            NewsShowName = showId is null ? null : _fixture.CreateTitle()
        };
        _reports.Add(report);
        return report;
    }

    private Task<NewsReportShowClearPreview> Preview(params Guid[] reportIds) =>
        _mocker.CreateInstance<NewsReportShowClearPreviewService>().PreviewAsync(
            new NewsReportNewsShowMoveCommand(null, reportIds), CancellationToken.None);

    private void VerifyNothingWritten()
    {
        _mocker.GetMock<INewsReportRepository>().Verify(r => r.Save(It.IsAny<NewsReport>()), Times.Never);
        _mocker.GetMock<IParentIndexingLockStore>().Invocations.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A trial run of clearing the show lists the reports that would be cleared with the show they hold now, and " +
        "those already without a show, and saves nothing and takes no indexing lock.")]
    public async Task plans_clear_without_writing()
    {
        // Arrange
        var showId = _fixture.CreateGuid();
        var onShow = SeedReport(showId);
        var atDesk = SeedReport(null);

        // Act
        var preview = await Preview(onShow.Id, atDesk.Id);

        // Assert
        preview.Status.Should().Be(NewsReportShowClearPreviewStatus.Planned);
        preview.Error.Should().BeNull();
        preview.Classification!.ToClear.Should().ContainSingle(r => r.Id == onShow.Id && r.NewsShowId == showId);
        preview.Classification.AlreadyCleared.Should().Equal(atDesk.Id);
        onShow.NewsShowId.Should().Be(showId);
        VerifyNothingWritten();
    }

    [Fact(DisplayName =
        "A trial run refuses what the write would refuse: an id that is not a news report, and an id that is a film.")]
    public async Task refuses_as_the_write_would()
    {
        // Arrange
        var onShow = SeedReport(_fixture.CreateGuid());
        var missing = _fixture.CreateGuid();
        var film = new Film(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        _films.Add(film);

        // Act
        var preview = await Preview(onShow.Id, missing, film.Id);

        // Assert
        preview.Error.Should().NotBeNull();
        preview.Classification!.NotFound.Should().Contain(missing);
        preview.Classification.Conflicts.Should().Equal(film.Id);
        VerifyNothingWritten();
    }

    [Fact(DisplayName =
        "A trial run refuses a report whose news organisation no longer exists, as the write would.")]
    public async Task refuses_missing_organisation()
    {
        // Arrange
        var report = SeedReport(_fixture.CreateGuid());
        _organisations.Clear();

        // Act
        var preview = await Preview(report.Id);

        // Assert
        preview.Error.Should().Contain(report.NewsOrganisationId.ToString());
    }

    [Fact(DisplayName = "A trial run with no report ids is a bad request, like the write.")]
    public async Task empty_request_is_bad_request()
    {
        // Arrange
        Guid[] none = [];

        // Act
        var preview = await Preview(none);

        // Assert
        preview.Status.Should().Be(NewsReportShowClearPreviewStatus.BadRequest);
    }
}
