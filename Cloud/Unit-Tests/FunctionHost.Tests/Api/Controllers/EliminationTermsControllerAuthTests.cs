using System.Net;
using Api.Configuration;
using Api.Factories;
using Api.Handlers;
using Api.Handlers.EliminationTerms;
using Azure.Diagnostics;
using FluentAssertions;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Auth0.Models;
using Xunit;

namespace FunctionHost.Tests.Api.Controllers;

public class EliminationTermsControllerAuthTests
{
    private readonly AutoMocker _mocker = new();
    private ClientPrincipal? _principal;

    public EliminationTermsControllerAuthTests()
    {
        _mocker.Use(Options.Create(new HostingOptions { TestMode = false, UserRoles = [] }));
        _mocker.GetMock<IClientPrincipalFactory>()
            .Setup(f => f.CreateAsync(It.IsAny<HttpRequestData>()))
            .ReturnsAsync(() => _principal);
        _mocker.GetMock<IClientPrincipalFactory>()
            .Setup(f => f.CreateForMcpReadAsync(It.IsAny<HttpRequestData>()))
            .ReturnsAsync(() => _principal == null ? null : new McpReadPrincipal(_principal, false));
        _mocker.GetMock<IMemoryProbeOrchestrator>()
            .Setup(m => m.Start(It.IsAny<string>()))
            .Returns(Mock.Of<IMemoryProbeScope>());
    }

    [Theory(DisplayName =
        "INTEGRITY: Elimination terms GET, POST and DELETE require the admin permission: a curate-only or curate:supervised-only caller gets 401 and no handler runs (#1975).")]
    [InlineData("curate", "GET")]
    [InlineData("curate", "POST")]
    [InlineData("curate", "DELETE")]
    [InlineData("curate", "MATCHES")]
    [InlineData("curate:supervised", "GET")]
    [InlineData("curate:supervised", "POST")]
    [InlineData("curate:supervised", "DELETE")]
    [InlineData("curate:supervised", "MATCHES")]
    public async Task routes_reject_non_admin_callers(string permission, string method)
    {
        // Arrange
        UsePermission(permission);
        var sut = _mocker.CreateInstance<global::Api.Controllers.EliminationTermsController>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse(method);

        // Act
        var result = await Invoke(sut, method, req.Object);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        _mocker.GetMock<IGetEliminationTermMatchesHandler>().VerifyNoOtherCalls();
        _mocker.GetMock<IGetEliminationTermsHandler>().Verify(
            h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<CancellationToken>()), Times.Never);
        _mocker.GetMock<IPostEliminationTermHandler>().Verify(
            h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<global::Api.Dtos.AddEliminationTermRequest>(),
                It.IsAny<CancellationToken>()), Times.Never);
        _mocker.GetMock<IDeleteEliminationTermHandler>().Verify(
            h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Theory(DisplayName =
        "INTEGRITY: Elimination terms GET, POST and DELETE run their handler for an admin caller (#1975).")]
    [InlineData("GET")]
    [InlineData("POST")]
    [InlineData("DELETE")]
    [InlineData("MATCHES")]
    public async Task routes_allow_admin(string method)
    {
        // Arrange
        UsePermission("admin");
        _mocker.GetMock<IGetEliminationTermsHandler>()
            .Setup(h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IHandlerContext ctx, CancellationToken _) => ctx.Ok());
        _mocker.GetMock<IPostEliminationTermHandler>()
            .Setup(h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<global::Api.Dtos.AddEliminationTermRequest>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((IHandlerContext ctx, global::Api.Dtos.AddEliminationTermRequest _, CancellationToken _) =>
                ctx.Ok());
        _mocker.GetMock<IDeleteEliminationTermHandler>()
            .Setup(h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IHandlerContext ctx, string _, CancellationToken _) => ctx.Ok());
        _mocker.GetMock<IGetEliminationTermMatchesHandler>()
            .Setup(h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IHandlerContext ctx, string _, CancellationToken _) => ctx.Ok());
        var sut = _mocker.CreateInstance<global::Api.Controllers.EliminationTermsController>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse(method);

        // Act
        var result = await Invoke(sut, method, req.Object);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private static Task<HttpResponseData> Invoke(
        global::Api.Controllers.EliminationTermsController sut, string method, HttpRequestData req) =>
        method switch
        {
            "GET" => sut.Get(req, null!, CancellationToken.None),
            "POST" => sut.Post(req, null!, new global::Api.Dtos.AddEliminationTermRequest { Term = "bible study" },
                CancellationToken.None),
            "MATCHES" => sut.GetMatches(req, "bible study", null!, CancellationToken.None),
            _ => sut.Delete(req, "bible study", null!, CancellationToken.None)
        };

    private void UsePermission(string permission)
    {
        _principal = new ClientPrincipal
        {
            Claims = [new ClientPrincipalClaim { Type = "permissions", Value = permission }]
        };
    }
}
