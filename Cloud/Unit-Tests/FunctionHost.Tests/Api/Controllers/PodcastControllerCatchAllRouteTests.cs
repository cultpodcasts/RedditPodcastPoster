using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using Api.Configuration;
using Api.Controllers;
using Api.Factories;
using Api.Handlers;
using Api.Handlers.Podcasts;
using Api.Models;
using Azure.Diagnostics;
using FluentAssertions;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Auth0.Models;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using Xunit;

namespace FunctionHost.Tests.Api.Controllers;

/// <summary>
/// #2067: the Functions host tries HTTP routes in function-name order (#1943), so PodcastGetSlash
/// (<c>podcast/{*podcastIdentifier}</c>) takes any GET under <c>podcast/</c> whose function name sorts after it.
/// The catch-all must dispatch those requests itself, through each route's own permission.
/// </summary>
public class PodcastControllerCatchAllRouteTests
{
    private readonly AutoMocker _mocker = new();
    private readonly DomainTestFixture _fixture = new();

    public PodcastControllerCatchAllRouteTests()
    {
        _mocker.Use(Options.Create(new HostingOptions { TestMode = false, UserRoles = [] }));
        _mocker.GetMock<IMemoryProbeOrchestrator>()
            .Setup(m => m.Start(It.IsAny<string>()))
            .Returns(Mock.Of<IMemoryProbeScope>());
        _mocker.GetMock<IGetPodcastMergePreviewHandler>()
            .Setup(h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IHandlerContext ctx, Guid _, CancellationToken _) => ctx.Ok());
        _mocker.GetMock<IGetPodcastKindTransferStatusHandler>()
            .Setup(h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IHandlerContext ctx, Guid _, CancellationToken _) => ctx.Ok());
    }

    private void CallerHas(string permission) =>
        _mocker.GetMock<IClientPrincipalFactory>()
            .Setup(f => f.CreateAsync(It.IsAny<HttpRequestData>()))
            .ReturnsAsync(new ClientPrincipal
            {
                Claims = [new ClientPrincipalClaim { Type = "permissions", Value = permission }]
            });

    private async Task<HttpStatusCode> Get(string path)
    {
        var sut = _mocker.CreateInstance<PodcastController>();
        var (request, _) = HttpTestHelpers.CreateRequestResponse("GET");
        return (await sut.GetByIdentifierCatchAll(request.Object, path, CancellationToken.None)).StatusCode;
    }

    [Theory(DisplayName = "'{guid}/merge-preview' on the catch-all is the merge preview, for an admin only.")]
    [InlineData("admin", HttpStatusCode.OK, 1)]
    [InlineData("curate", HttpStatusCode.Unauthorized, 0)]
    public async Task merge_preview_is_dispatched_behind_admin(string permission, HttpStatusCode expected, int calls)
    {
        // Arrange
        CallerHas(permission);
        var podcastId = _fixture.CreateGuid();

        // Act
        var status = await Get($"{podcastId}/merge-preview");

        // Assert
        status.Should().Be(expected);
        _mocker.GetMock<IGetPodcastMergePreviewHandler>().Verify(
            h => h.Handle(It.IsAny<IHandlerContext>(), podcastId, It.IsAny<CancellationToken>()), Times.Exactly(calls));
    }

    [Theory(DisplayName = "'{guid}/kind' on the catch-all is the kind-transfer status, for a curator only.")]
    [InlineData("curate", HttpStatusCode.OK, 1)]
    [InlineData("submit", HttpStatusCode.Unauthorized, 0)]
    public async Task kind_status_is_dispatched_behind_curate(string permission, HttpStatusCode expected, int calls)
    {
        // Arrange
        CallerHas(permission);
        var podcastId = _fixture.CreateGuid();

        // Act
        var status = await Get($"{podcastId}/kind");

        // Assert
        status.Should().Be(expected);
        _mocker.GetMock<IGetPodcastKindTransferStatusHandler>().Verify(
            h => h.Handle(It.IsAny<IHandlerContext>(), podcastId, It.IsAny<CancellationToken>()), Times.Exactly(calls));
    }

    [Fact(DisplayName =
        "Every typed GET under podcast/ that the host would give to the catch-all has a continuation in it.")]
    public void every_shadowed_get_route_has_a_continuation()
    {
        // Arrange
        var shadowed = typeof(PodcastController).Assembly.GetTypes()
            .SelectMany(type => type.GetMethods())
            .Select(method => (
                method.GetCustomAttribute<FunctionAttribute>()?.Name,
                Trigger: method.GetParameters()
                    .Select(p => p.GetCustomAttribute<HttpTriggerAttribute>())
                    .FirstOrDefault(a => a != null)))
            .Where(x => x.Name != null && x.Trigger?.Route != null &&
                        x.Trigger.Methods?.Contains("get") == true &&
                        x.Trigger.Route.StartsWith("podcast/", StringComparison.Ordinal) &&
                        string.Compare(x.Name, "PodcastGetSlash", StringComparison.OrdinalIgnoreCase) > 0)
            .Select(x => Regex.Replace(x.Trigger!.Route!["podcast/".Length..], @"\{[^}]*\}",
                _ => _fixture.CreateGuid().ToString()))
            .ToList();

        // Act
        var unhandled = shadowed
            .Where(path => PodcastGetRouteResolver.ForCatchAll(path).ContinuesAs ==
                           PodcastGetContinuation.GetByIdentifier)
            .ToList();

        // Assert
        shadowed.Should().NotBeEmpty();
        unhandled.Should().BeEmpty();
    }
}
