using Api.Dtos;
using Api.Handlers;
using Api.Handlers.News;
using Api.Models;
using Api.Services.News;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.News;
using Xunit;

namespace FunctionHost.Tests.Api.Handlers;

/// <summary>#1963: GET newsreport/{id} returns the report's current news show so the edit dialog can show it.</summary>
public class GetNewsReportShowFieldsRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly Mock<IHandlerContext> _ctx;

    public GetNewsReportShowFieldsRules()
    {
        _ctx = _mocker.GetMock<IHandlerContext>();
        _ctx.Setup(c => c.Ok(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((object _, CancellationToken _) => null!);
    }

    private NewsReport Report() => new(_fixture.CreateTitle())
    {
        Id = _fixture.CreateGuid(),
        NewsOrganisationId = _fixture.CreateGuid(),
        NewsOrganisationName = _fixture.CreateTitle()
    };

    private async Task<NewsReportDto> Get(NewsReport report)
    {
        _mocker.GetMock<INewsReportService>()
            .Setup(s => s.GetAsync(report.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NewsReportGetResult(NewsReportGetStatus.Found, report));
        NewsReportDto? returned = null;
        _ctx.Setup(c => c.Ok(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .Callback((object dto, CancellationToken _) => returned = (NewsReportDto)dto)
            .ReturnsAsync((object _, CancellationToken _) => null!);
        var sut = _mocker.CreateInstance<GetNewsReportHandler>();

        await sut.Handle(_ctx.Object, report.Id, CancellationToken.None);

        return returned!;
    }

    [Fact(DisplayName =
        "A report in a news show returns that show's id and name, with the organisation id and name unchanged, so the edit dialog shows the current show.")]
    public async Task show_report_returns_show_id_and_name()
    {
        // Arrange
        var report = Report();
        report.NewsShowId = _fixture.CreateGuid();
        report.NewsShowName = _fixture.CreateTitle();

        // Act
        var dto = await Get(report);

        // Assert
        dto.NewsShowId.Should().Be(report.NewsShowId);
        dto.NewsShowName.Should().Be(report.NewsShowName);
        dto.NewsOrganisationId.Should().Be(report.NewsOrganisationId);
        dto.NewsOrganisationName.Should().Be(report.NewsOrganisationName);
    }

    [Fact(DisplayName =
        "A desk report returns a null news show id and name, because it belongs to no show.")]
    public async Task desk_report_returns_null_show_fields()
    {
        // Arrange
        var report = Report();

        // Act
        var dto = await Get(report);

        // Assert
        dto.NewsShowId.Should().BeNull();
        dto.NewsShowName.Should().BeNull();
        dto.NewsOrganisationId.Should().Be(report.NewsOrganisationId);
    }
}
