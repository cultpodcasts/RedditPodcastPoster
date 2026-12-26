using System.Net;
using Api.Configuration;
using Api.Controllers;
using Api.Dtos;
using Api.Factories;
using Api.Handlers;
using Api.Handlers.Episodes;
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

/// <summary>cultpodcasts/Api#501: the read permission reaches the news previews, never the writes.</summary>
public class NewsPreviewRouteAuthTests
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private ClientPrincipal? _principal;

    public NewsPreviewRouteAuthTests()
    {
        _mocker.Use(Options.Create(new HostingOptions { TestMode = false, UserRoles = [] }));
        _mocker.GetMock<IClientPrincipalFactory>()
            .Setup(f => f.CreateAsync(It.IsAny<HttpRequestData>()))
            .ReturnsAsync(() => _principal);
        _mocker.GetMock<IMemoryProbeOrchestrator>()
            .Setup(m => m.Start(It.IsAny<string>()))
            .Returns(Mock.Of<IMemoryProbeScope>());
        _mocker.GetMock<IPostNewsShowCreatePreviewHandler>()
            .Setup(h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<NewsShowCreateCommand>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((IHandlerContext ctx, NewsShowCreateCommand _, CancellationToken _) => ctx.Ok());
        _mocker.GetMock<IPostEpisodeNewsMovePreviewHandler>()
            .Setup(h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<EpisodeNewsMoveCommand>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((IHandlerContext ctx, EpisodeNewsMoveCommand _, CancellationToken _) => ctx.Ok());
    }

    private void UsePermission(string permission) =>
        _principal = new ClientPrincipal
        {
            Claims = [new ClientPrincipalClaim { Type = "permissions", Value = permission }]
        };

    [Theory(DisplayName = "The news previews accept a curator and the agent read permission.")]
    [InlineData("curate")]
    [InlineData("read:mcp")]
    public async Task previews_accept(string permission)
    {
        // Arrange
        UsePermission(permission);
        var shows = _mocker.CreateInstance<NewsShowController>();
        var episodes = _mocker.CreateInstance<EpisodeController>();
        var (showRequest, _) = HttpTestHelpers.CreateRequestResponse("POST");
        var (moveRequest, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var show = await shows.PreviewCreate(showRequest.Object, new NewsShowCreateRequest(), CancellationToken.None);
        var move = await episodes.PreviewMoveToNews(
            moveRequest.Object, _fixture.CreateGuid(), _fixture.CreateGuid(), null!, null, CancellationToken.None);

        // Assert
        show.StatusCode.Should().Be(HttpStatusCode.OK);
        move.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact(DisplayName = "The agent read permission is never accepted on the news write routes.")]
    public async Task writes_reject_read_permission()
    {
        // Arrange
        UsePermission("read:mcp");
        var shows = _mocker.CreateInstance<NewsShowController>();
        var episodes = _mocker.CreateInstance<EpisodeController>();
        var (showRequest, _) = HttpTestHelpers.CreateRequestResponse("POST");
        var (moveRequest, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var show = await shows.Create(showRequest.Object, new NewsShowCreateRequest(), CancellationToken.None);
        var move = await episodes.MoveToNews(
            moveRequest.Object, _fixture.CreateGuid(), _fixture.CreateGuid(), null!, null, CancellationToken.None);

        // Assert
        show.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        move.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
