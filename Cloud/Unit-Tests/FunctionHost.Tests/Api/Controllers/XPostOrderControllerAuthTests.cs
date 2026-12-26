using System.Net;
using FluentAssertions;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using Api.Configuration;
using Api.Factories;
using Api.Handlers;
using Api.Handlers.XPostOrder;
using Azure.Diagnostics;
using RedditPodcastPoster.Auth0.Models;
using Xunit;

namespace FunctionHost.Tests.Api.Controllers;

public class XPostOrderControllerAuthTests
{
    private readonly AutoMocker _mocker = new();
    private ClientPrincipal? _principal;

    public XPostOrderControllerAuthTests()
    {
        _mocker.Use(Options.Create(new HostingOptions { TestMode = false, UserRoles = [] }));
        _mocker.GetMock<IClientPrincipalFactory>()
            .Setup(f => f.CreateAsync(It.IsAny<HttpRequestData>()))
            .ReturnsAsync(() => _principal);
        _mocker.GetMock<IMemoryProbeOrchestrator>()
            .Setup(m => m.Start(It.IsAny<string>()))
            .Returns(Mock.Of<IMemoryProbeScope>());
    }

    [Fact(DisplayName =
        "INTEGRITY: X post order GET requires admin permission, because the order steers paid X posting like publish and the discovery schedule (not curate).")]
    public async Task get_requires_admin_rejects_curate_only()
    {
        // Arrange
        UsePermission("curate");
        var sut = _mocker.CreateInstance<global::Api.Controllers.XPostOrderController>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");

        // Act
        var result = await sut.Get(req.Object, null!, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        _mocker.GetMock<IGetXPostOrderHandler>().Verify(
            h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "INTEGRITY: X post order PUT requires admin permission, because writing the order decides which items spend the daily X budget.")]
    public async Task put_requires_admin_rejects_curate_only()
    {
        // Arrange
        UsePermission("curate");
        var sut = _mocker.CreateInstance<global::Api.Controllers.XPostOrderController>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("PUT");
        var body = new global::Api.Dtos.XPostOrderUpdateRequest { Items = [] };

        // Act
        var result = await sut.Put(req.Object, null!, body, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        _mocker.GetMock<IPutXPostOrderHandler>().Verify(
            h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<global::Api.Dtos.XPostOrderUpdateRequest>(),
                It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "INTEGRITY: X post order PUT with admin permission reaches the handler, because the curator must be able to write the order.")]
    public async Task put_allows_admin()
    {
        // Arrange
        UsePermission("admin");
        _mocker.GetMock<IPutXPostOrderHandler>()
            .Setup(h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<global::Api.Dtos.XPostOrderUpdateRequest>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((IHandlerContext ctx, global::Api.Dtos.XPostOrderUpdateRequest _, CancellationToken _) =>
                ctx.Accepted());
        var sut = _mocker.CreateInstance<global::Api.Controllers.XPostOrderController>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("PUT");

        // Act
        var result = await sut.Put(req.Object, null!, new global::Api.Dtos.XPostOrderUpdateRequest { Items = [] },
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Accepted);
    }

    [Theory(DisplayName =
        "INTEGRITY: X post queue GET requires admin permission, because it shows what paid X posting will post, like the order route (not curate).")]
    [InlineData("curate", 0)]
    [InlineData("admin", 1)]
    public async Task queue_get_requires_admin(string permission, int handled)
    {
        // Arrange
        UsePermission(permission);
        _mocker.GetMock<IGetXPostQueueHandler>()
            .Setup(h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IHandlerContext ctx, CancellationToken _) => ctx.Accepted());
        var sut = _mocker.CreateInstance<global::Api.Controllers.XPostOrderController>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");

        // Act
        await sut.GetQueue(req.Object, null!, CancellationToken.None);

        // Assert
        _mocker.GetMock<IGetXPostQueueHandler>().Verify(
            h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<CancellationToken>()), Times.Exactly(handled));
    }

    private void UsePermission(string permission) =>
        _principal = new ClientPrincipal
        {
            Claims = [new ClientPrincipalClaim { Type = "permissions", Value = permission }]
        };
}
