using Api.Configuration;
using Api.Controllers;
using Api.Dtos;
using Api.Factories;
using Api.Handlers.Episodes;
using Api.Handlers.News;
using Api.Handlers.Podcasts;
using Azure.Diagnostics;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Auth0.Models;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using Xunit;

namespace FunctionHost.Tests.Api.Controllers;

/// <summary>#2167: the agent read permission runs the look-only previews and never the writes.</summary>
public class MovePreviewRouteAuthTests
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    public MovePreviewRouteAuthTests()
    {
        _mocker.Use(Options.Create(new HostingOptions { TestMode = false, UserRoles = [] }));
        _mocker.GetMock<IClientPrincipalFactory>()
            .Setup(f => f.CreateAsync(It.IsAny<HttpRequestData>()))
            .ReturnsAsync(new ClientPrincipal
            {
                Claims = [new ClientPrincipalClaim { Type = "permissions", Value = "read:mcp" }]
            });
        _mocker.GetMock<IMemoryProbeOrchestrator>()
            .Setup(m => m.Start(It.IsAny<string>()))
            .Returns(Mock.Of<IMemoryProbeScope>());
    }

    private static HttpRequestData Request() => HttpTestHelpers.CreateRequestResponse("POST").Item1.Object;

    private int Handled<T>() where T : class => _mocker.GetMock<T>().Invocations.Count;

    [Fact(DisplayName = "The agent read permission runs every move, attach, transfer and edit preview.")]
    public async Task previews_accept_read_permission()
    {
        // Arrange
        var id = _fixture.CreateGuid();
        var news = _mocker.CreateInstance<NewsShowController>();
        var report = _mocker.CreateInstance<NewsReportController>();
        var podcast = _mocker.CreateInstance<PodcastController>();
        var episode = _mocker.CreateInstance<EpisodeController>();

        // Act
        await news.PreviewMoveReports(Request(), id, null, CancellationToken.None);
        await news.PreviewPatch(Request(), id, new NewsShowChangeRequest(), CancellationToken.None);
        await report.PreviewMoveToFilm(Request(), id, null, CancellationToken.None);
        await podcast.PreviewTransferKind(Request(), id, new PodcastKindTransferRequest(), CancellationToken.None);
        await episode.PreviewMoveToFilm(Request(), id, id, null, CancellationToken.None);
        await episode.PreviewAttachYouTubeAlternate(
            Request(), id, id,
            new EpisodeYouTubeAlternateAttachRequest { TargetId = id, TargetKind = "Film" },
            CancellationToken.None);

        // Assert
        Assert.Equal(
            [1, 1, 1, 1, 1, 1],
            [
                Handled<IPostNewsReportNewsShowMovePreviewHandler>(),
                Handled<IPostNewsShowChangePreviewHandler>(),
                Handled<IPostNewsReportFilmMovePreviewHandler>(),
                Handled<IPostPodcastKindTransferPreviewHandler>(),
                Handled<IPostEpisodeFilmMovePreviewHandler>(),
                Handled<IPostEpisodeYouTubeAlternatePreviewHandler>()
            ]);
    }

    [Fact(DisplayName = "The agent read permission never runs the matching write routes.")]
    public async Task writes_reject_read_permission()
    {
        // Arrange
        var id = _fixture.CreateGuid();
        var news = _mocker.CreateInstance<NewsShowController>();
        var report = _mocker.CreateInstance<NewsReportController>();
        var podcast = _mocker.CreateInstance<PodcastController>();
        var episode = _mocker.CreateInstance<EpisodeController>();

        // Act
        await news.MoveReports(Request(), id, null, CancellationToken.None);
        await report.MoveToFilm(Request(), id, null, CancellationToken.None);
        await podcast.TransferKind(Request(), id, new PodcastKindTransferRequest(), CancellationToken.None);
        await episode.MoveToFilm(Request(), id, id, null!, null, CancellationToken.None);

        // Assert
        Assert.Equal(
            [0, 0, 0, 0],
            [
                Handled<IPostNewsReportNewsShowMoveHandler>(),
                Handled<IPostNewsReportFilmMoveHandler>(),
                Handled<IPostPodcastKindTransferHandler>(),
                Handled<IPostEpisodeFilmMoveHandler>()
            ]);
    }
}
