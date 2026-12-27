using System.Net;
using Api.Configuration;
using Api.Controllers;
using Api.Factories;
using Api.Handlers;
using Api.Handlers.News;
using Azure.Diagnostics;
using FluentAssertions;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Auth0.Models;
using Xunit;

namespace FunctionHost.Tests.Api.Controllers;

/// <summary>
/// #1943: the Functions host tries HTTP routes in function-name order, so the catch-all NewsOrganisationGetSlash
/// (<c>newsorganisation/{*id}</c>) sorts before NewsOrganisationShowsGet and receives
/// <c>GET newsorganisation/{guid}/shows</c> as the identifier "{guid}/shows". Reproduced with <c>func start</c>
/// (the request answered by the catch-all). The catch-all must therefore dispatch the shows request itself.
/// </summary>
public class NewsOrganisationControllerShowsRouteTests
{
    private readonly AutoMocker _mocker = new();

    public NewsOrganisationControllerShowsRouteTests()
    {
        _mocker.Use(Options.Create(new HostingOptions { TestMode = false, UserRoles = [] }));
        _mocker.GetMock<IClientPrincipalFactory>()
            .Setup(f => f.CreateAsync(It.IsAny<HttpRequestData>()))
            .ReturnsAsync(new ClientPrincipal { Claims = [new ClientPrincipalClaim { Type = "permissions", Value = "curate" }] });
        _mocker.GetMock<IMemoryProbeOrchestrator>()
            .Setup(m => m.Start(It.IsAny<string>()))
            .Returns(Mock.Of<IMemoryProbeScope>());
        _mocker.GetMock<IGetNewsOrganisationShowsHandler>()
            .Setup(h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IHandlerContext ctx, Guid _, CancellationToken _) => ctx.Ok());
        _mocker.GetMock<IGetNewsOrganisationHandler>()
            .Setup(h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IHandlerContext ctx, string _, CancellationToken _) => ctx.Ok());
    }

    [Fact(DisplayName =
        "When the catch-all NewsOrganisationGetSlash receives '{guid}/shows' it lists that organisation's shows and never reads it as an organisation name, because the host routes GET newsorganisation/{guid}/shows to the catch-all (#1943).")]
    public async Task catch_all_dispatches_guid_shows_to_the_shows_handler()
    {
        // Arrange
        var organisationId = Guid.NewGuid();
        var sut = _mocker.CreateInstance<NewsOrganisationController>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");

        // Act
        var result = await sut.GetSlash(req.Object, $"{organisationId}/shows", CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.OK);
        _mocker.GetMock<IGetNewsOrganisationShowsHandler>().Verify(
            h => h.Handle(It.IsAny<IHandlerContext>(), organisationId, It.IsAny<CancellationToken>()), Times.Once);
        _mocker.GetMock<IGetNewsOrganisationHandler>().Verify(
            h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Theory(DisplayName =
        "When the catch-all NewsOrganisationGetSlash receives a name that contains '/' (or ends '/shows' without a guid) it looks the organisation up by that identifier, because only '{guid}/shows' is the shows route.")]
    [InlineData("ANC 24/7")]
    [InlineData("Some Org/shows")]
    [InlineData("8a67dc27-8c17-44e6-b993-fcb924c539e4/shows/extra")]
    public async Task catch_all_keeps_resolving_slash_names(string identifier)
    {
        // Arrange
        var sut = _mocker.CreateInstance<NewsOrganisationController>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");

        // Act
        await sut.GetSlash(req.Object, identifier, CancellationToken.None);

        // Assert
        _mocker.GetMock<IGetNewsOrganisationHandler>().Verify(
            h => h.Handle(It.IsAny<IHandlerContext>(), identifier, It.IsAny<CancellationToken>()), Times.Once);
        _mocker.GetMock<IGetNewsOrganisationShowsHandler>().Verify(
            h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
