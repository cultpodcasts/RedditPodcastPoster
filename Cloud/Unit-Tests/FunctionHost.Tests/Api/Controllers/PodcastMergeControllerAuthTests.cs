using Api.Configuration;
using Api.Factories;
using Api.Handlers;
using Api.Handlers.Podcasts;
using Api.Models;
using Azure.Diagnostics;
using FluentAssertions;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Auth0.Models;
using Xunit;

namespace FunctionHost.Tests.Api.Controllers;

public class PodcastMergeControllerAuthTests
{
    private readonly AutoMocker _mocker = new();
    private ClientPrincipal? _principal;

    public PodcastMergeControllerAuthTests()
    {
        _mocker.Use(Options.Create(new HostingOptions { TestMode = false, UserRoles = [] }));
        _mocker.GetMock<IClientPrincipalFactory>()
            .Setup(f => f.CreateAsync(It.IsAny<HttpRequestData>()))
            .ReturnsAsync(() => _principal);
        _mocker.GetMock<IMemoryProbeOrchestrator>()
            .Setup(m => m.Start(It.IsAny<string>()))
            .Returns(Mock.Of<IMemoryProbeScope>());
    }

    [Theory(DisplayName =
        "INTEGRITY: the podcast merge preview requires admin permission, because merging podcasts is an admin action.")]
    [InlineData("curate", 0)]
    [InlineData("admin", 1)]
    public async Task preview_requires_admin(string permission, int handled)
    {
        // Arrange
        _principal = new ClientPrincipal
        {
            Claims = [new ClientPrincipalClaim { Type = "permissions", Value = permission }]
        };
        _mocker.GetMock<IGetPodcastMergePreviewHandler>()
            .Setup(h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IHandlerContext ctx, Guid _, CancellationToken _) => ctx.Ok());
        var sut = _mocker.CreateInstance<global::Api.Controllers.PodcastMergeController>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");

        // Act
        await sut.Preview(req.Object, Guid.NewGuid(), CancellationToken.None);

        // Assert
        _mocker.GetMock<IGetPodcastMergePreviewHandler>().Verify(
            h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Exactly(handled));
    }

    [Theory(DisplayName = "INTEGRITY: undoing a podcast merge requires admin permission.")]
    [InlineData("curate", 0)]
    [InlineData("admin", 1)]
    public async Task undo_requires_admin(string permission, int handled)
    {
        // Arrange
        _principal = new ClientPrincipal
        {
            Claims = [new ClientPrincipalClaim { Type = "permissions", Value = permission }]
        };
        _mocker.GetMock<IPostPodcastMergeUndoHandler>()
            .Setup(h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<PodcastMergeUndoCommand>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((IHandlerContext ctx, PodcastMergeUndoCommand _, CancellationToken _) => ctx.Ok());
        var sut = _mocker.CreateInstance<global::Api.Controllers.PodcastMergeController>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        await sut.Undo(req.Object, Guid.NewGuid(), Guid.NewGuid(), CancellationToken.None);

        // Assert
        _mocker.GetMock<IPostPodcastMergeUndoHandler>().Verify(
            h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<PodcastMergeUndoCommand>(),
                It.IsAny<CancellationToken>()),
            Times.Exactly(handled));
    }
}
