using System.Net;
using Api.Configuration;
using Api.Controllers;
using Api.Dtos;
using Api.Factories;
using Api.Handlers;
using Api.Handlers.Catalogue;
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

/// <summary>A news show rename is a command and admin only, like the other catalogue renames (#1414).</summary>
public class NewsShowControllerRenameAuthTests
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private ClientPrincipal? _principal;

    public NewsShowControllerRenameAuthTests()
    {
        _mocker.Use(Options.Create(new HostingOptions { TestMode = false, UserRoles = [] }));
        _mocker.GetMock<IClientPrincipalFactory>()
            .Setup(f => f.CreateAsync(It.IsAny<HttpRequestData>()))
            .ReturnsAsync(() => _principal);
        _mocker.GetMock<IMemoryProbeOrchestrator>()
            .Setup(m => m.Start(It.IsAny<string>()))
            .Returns(Mock.Of<IMemoryProbeScope>());
        _mocker.GetMock<ICatalogueRenameHandler>()
            .Setup(h => h.HandleNewsShow(It.IsAny<IHandlerContext>(), It.IsAny<CatalogueRenameCommand>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((IHandlerContext ctx, CatalogueRenameCommand _, CancellationToken _) => ctx.Ok());
    }

    [Fact(DisplayName =
        "When POST newsshow/name is called with an admin JWT, HandleRequest authorises and passes the identifier and new name to the rename handler, because only an admin may rename a news show.")]
    public async Task rename_accepts_admin()
    {
        // Arrange
        UsePermission("admin");
        var sut = _mocker.CreateInstance<NewsShowController>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");
        var identifier = _fixture.CreateTitle();
        var newName = _fixture.CreateTitle();

        // Act
        var result = await sut.Rename(
            req.Object, identifier, new CatalogueRenameRequest { NewName = newName }, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.OK);
        _mocker.GetMock<ICatalogueRenameHandler>().Verify(
            h => h.HandleNewsShow(
                It.IsAny<IHandlerContext>(),
                It.Is<CatalogueRenameCommand>(c => c.Identifier == identifier && c.NewName == newName),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "When POST newsshow/name is called with a curate-only JWT, HandleRequest rejects it and does not call the rename handler, because renaming a news show is admin only.")]
    public async Task rename_rejects_curate_only()
    {
        // Arrange
        UsePermission("curate");
        var sut = _mocker.CreateInstance<NewsShowController>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await sut.Rename(
            req.Object, _fixture.CreateTitle(), new CatalogueRenameRequest { NewName = _fixture.CreateTitle() },
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        _mocker.GetMock<ICatalogueRenameHandler>().Verify(
            h => h.HandleNewsShow(It.IsAny<IHandlerContext>(), It.IsAny<CatalogueRenameCommand>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "The slash twin of POST newsshow/name applies the same admin-only rule, because a name containing a slash must not bypass authorisation.")]
    public async Task rename_slash_rejects_curate_only()
    {
        // Arrange
        UsePermission("curate");
        var sut = _mocker.CreateInstance<NewsShowController>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await sut.RenameSlash(
            req.Object, "Synthetic/Show", new CatalogueRenameRequest { NewName = _fixture.CreateTitle() },
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    private void UsePermission(string permission)
    {
        _principal = new ClientPrincipal
        {
            Claims = [new ClientPrincipalClaim { Type = "permissions", Value = permission }]
        };
    }
}
