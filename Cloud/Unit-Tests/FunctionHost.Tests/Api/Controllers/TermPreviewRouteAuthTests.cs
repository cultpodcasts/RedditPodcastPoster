using System.Net;
using Api.Configuration;
using Api.Controllers;
using Api.Dtos;
using Api.Factories;
using Api.Handlers;
using Api.Handlers.EliminationTerms;
using Api.Handlers.TitleCasingRules;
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

/// <summary>#2167: the term previews take the permissions of the term lists, plus the agent read permission.</summary>
public class TermPreviewRouteAuthTests
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private ClientPrincipal? _principal;

    public TermPreviewRouteAuthTests()
    {
        _mocker.Use(Options.Create(new HostingOptions { TestMode = false, UserRoles = [] }));
        _mocker.GetMock<IClientPrincipalFactory>()
            .Setup(f => f.CreateAsync(It.IsAny<HttpRequestData>()))
            .ReturnsAsync(() => _principal);
        _mocker.GetMock<IMemoryProbeOrchestrator>()
            .Setup(m => m.Start(It.IsAny<string>()))
            .Returns(Mock.Of<IMemoryProbeScope>());
        _mocker.GetMock<IPostEliminationTermDeletePreviewHandler>()
            .Setup(h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IHandlerContext ctx, string _, CancellationToken _) => ctx.Ok());
        _mocker.GetMock<IPostKnownTermDeletePreviewHandler>()
            .Setup(h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<TitleCasingRulesLanguageKnownTermDelete>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((IHandlerContext ctx, TitleCasingRulesLanguageKnownTermDelete _, CancellationToken _) =>
                ctx.Ok());
    }

    private void UsePermission(string permission) =>
        _principal = new ClientPrincipal
        {
            Claims = [new ClientPrincipalClaim { Type = "permissions", Value = permission }]
        };

    private async Task<HttpStatusCode[]> CallPreviews()
    {
        var elimination = _mocker.CreateInstance<EliminationTermsController>();
        var casing = _mocker.CreateInstance<TitleCasingRulesController>();
        var (first, _) = HttpTestHelpers.CreateRequestResponse("POST");
        var (second, _) = HttpTestHelpers.CreateRequestResponse("POST");
        var removeTerm = await elimination.PreviewDelete(
            first.Object, _fixture.CreateYouTubeId(), null!, CancellationToken.None);
        var removeKnown = await casing.PreviewDeleteKnownTerm(
            second.Object, "en", _fixture.CreateYouTubeId(), null!, CancellationToken.None);
        return [removeTerm.StatusCode, removeKnown.StatusCode];
    }

    [Theory(DisplayName = "The term previews accept an admin and the agent read permission.")]
    [InlineData("admin")]
    [InlineData("read:mcp")]
    public async Task previews_accept(string permission)
    {
        // Arrange
        UsePermission(permission);

        // Act
        var statuses = await CallPreviews();

        // Assert
        statuses.Should().AllBeEquivalentTo(HttpStatusCode.OK);
    }

    [Fact(DisplayName = "A curator without admin cannot use the term previews, because the term lists are admin-managed.")]
    public async Task previews_refuse_curator()
    {
        // Arrange
        UsePermission("curate");

        // Act
        var statuses = await CallPreviews();

        // Assert
        statuses.Should().AllBeEquivalentTo(HttpStatusCode.Unauthorized);
    }

    [Fact(DisplayName = "The agent read permission is never accepted on the term write routes.")]
    public async Task writes_reject_read_permission()
    {
        // Arrange
        UsePermission("read:mcp");
        var elimination = _mocker.CreateInstance<EliminationTermsController>();
        var casing = _mocker.CreateInstance<TitleCasingRulesController>();
        var (first, _) = HttpTestHelpers.CreateRequestResponse("DELETE");
        var (second, _) = HttpTestHelpers.CreateRequestResponse("DELETE");

        // Act
        var term = await elimination.Delete(first.Object, _fixture.CreateYouTubeId(), null!, CancellationToken.None);
        var known = await casing.DeleteKnownTerm(
            second.Object, "en", _fixture.CreateYouTubeId(), null!, CancellationToken.None);

        // Assert
        term.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        known.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
