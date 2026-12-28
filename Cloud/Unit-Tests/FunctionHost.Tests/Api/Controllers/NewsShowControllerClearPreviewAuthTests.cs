using System.Net;
using Api.Configuration;
using Api.Controllers;
using Api.Dtos;
using Api.Factories;
using Api.Handlers;
using Api.Handlers.News;
using Api.Models;
using Azure.Diagnostics;
using FluentAssertions;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Auth0.Models;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using Xunit;

namespace FunctionHost.Tests.Api.Controllers;

/// <summary>cultpodcasts/Api#412 D2: the read permission reaches the look-only preview, never the write.</summary>
public class NewsShowControllerClearPreviewAuthTests
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private ClientPrincipal? _principal;

    public NewsShowControllerClearPreviewAuthTests()
    {
        _mocker.Use(Options.Create(new HostingOptions { TestMode = false, UserRoles = [] }));
        _mocker.GetMock<IClientPrincipalFactory>()
            .Setup(f => f.CreateAsync(It.IsAny<HttpRequestData>()))
            .ReturnsAsync(() => _principal);
        _mocker.GetMock<IMemoryProbeOrchestrator>()
            .Setup(m => m.Start(It.IsAny<string>()))
            .Returns(Mock.Of<IMemoryProbeScope>());
        _mocker.GetMock<IPostNewsReportShowClearPreviewHandler>()
            .Setup(h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<NewsReportNewsShowMoveCommand>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((IHandlerContext ctx, NewsReportNewsShowMoveCommand _, CancellationToken _) => ctx.Ok());
    }

    private NewsReportNewsShowMoveRequest Request() => new() { ReportIds = [_fixture.CreateGuid()] };

    private void UsePermission(string permission) =>
        _principal = new ClientPrincipal
        {
            Claims = [new ClientPrincipalClaim { Type = "permissions", Value = permission }]
        };

    [Theory(DisplayName = "The clear-show trial run accepts a curator and the agent read permission.")]
    [InlineData("curate")]
    [InlineData("read:mcp")]
    public async Task preview_accepts(string permission)
    {
        // Arrange
        UsePermission(permission);
        var sut = _mocker.CreateInstance<NewsShowController>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await sut.PreviewClearReports(req.Object, Request(), CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact(DisplayName = "The agent read permission is never accepted on the clear-show write route.")]
    public async Task write_rejects_read_permission()
    {
        // Arrange
        UsePermission("read:mcp");
        var sut = _mocker.CreateInstance<NewsShowController>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await sut.ClearReports(req.Object, Request(), CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        _mocker.GetMock<IPostNewsReportNewsShowMoveHandler>().Verify(
            h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<NewsReportNewsShowMoveCommand>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }
}
