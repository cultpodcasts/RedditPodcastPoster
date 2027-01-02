using System.Collections.Specialized;
using System.Net;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using Api.Configuration;
using Api.Controllers;
using Api.Dtos;
using Api.Factories;
using Azure.Diagnostics;
using RedditPodcastPoster.Auth0.Models;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.UrlSubmission.Staging;
using Xunit;
using FunctionHost.Tests.Api;

namespace FunctionHost.Tests.Api.Controllers;

public class StagedSubmissionsControllerAuthTests
{
    private const string Curator = "curator|1";
    private const string Submitter = "submitter|2";
    private const string OtherSubmitter = "submitter|3";

    private readonly AutoMocker _mocker = new();

    [Fact(DisplayName =
        "When submitStaging is off, GET of a staged item answers 404 and reads nothing, so the new route is invisible to clients.")]
    public async Task flag_off_get_returns_not_found_without_reading()
    {
        // Arrange
        var sut = Build(enabled: false, scopes: ["curate"], subject: Curator, principalPresent: true);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");

        // Act
        var result = await sut.GetById(req.Object, Guid.NewGuid(), req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.NotFound);
        _mocker.GetMock<IStagedSubmissionService>().Verify(
            s => s.Get(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "When submitStaging is off, an anonymous GET of a staged item answers 404 rather than 401, so the flag hides the route from every caller.")]
    public async Task flag_off_anonymous_get_returns_not_found_not_unauthorised()
    {
        // Arrange
        var sut = Build(enabled: false, scopes: [], subject: null, principalPresent: false);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");

        // Act
        var result = await sut.GetById(req.Object, Guid.NewGuid(), req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.NotFound);
        _mocker.GetMock<IStagedSubmissionService>().Verify(
            s => s.Get(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "When submitStaging is off, an anonymous list of staged items answers 404 rather than 401 and reads nothing.")]
    public async Task flag_off_anonymous_list_returns_not_found_not_unauthorised()
    {
        // Arrange
        var sut = Build(enabled: false, scopes: [], subject: null, principalPresent: false);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");

        // Act
        var result = await sut.List(req.Object, req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.NotFound);
        _mocker.GetMock<IStagedSubmissionService>().Verify(
            s => s.List(It.IsAny<StagedSubmissionState?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "When submitStaging is off, list of staged items answers 404 and reads nothing.")]
    public async Task flag_off_list_returns_not_found_without_reading()
    {
        // Arrange
        var sut = Build(enabled: false, scopes: ["curate"], subject: Curator, principalPresent: true);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");

        // Act
        var result = await sut.List(req.Object, req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.NotFound);
        _mocker.GetMock<IStagedSubmissionService>().Verify(
            s => s.List(It.IsAny<StagedSubmissionState?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "A request with no principal is 401 on the staged GET route when the flag is on, so anonymous callers never read a staged item.")]
    public async Task missing_principal_get_returns_unauthorised()
    {
        // Arrange
        var sut = Build(enabled: true, scopes: [], subject: null, principalPresent: false);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");

        // Act
        var result = await sut.GetById(req.Object, Guid.NewGuid(), req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact(DisplayName =
        "A curator reads any subject's staged item, so the curator review queue shows every item.")]
    public async Task curator_gets_another_subjects_item()
    {
        // Arrange
        var item = StagedFor(OtherSubmitter);
        SetupGet(item);
        var sut = Build(enabled: true, scopes: ["curate"], subject: Curator, principalPresent: true);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");

        // Act
        var result = await sut.GetById(req.Object, item.Id, req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact(DisplayName =
        "A supervised curator reads their own staged items only: another subject's item is 404.")]
    public async Task supervised_curator_gets_not_found_for_another_subjects_item()
    {
        // Arrange
        var item = StagedFor(OtherSubmitter);
        SetupGet(item);
        var sut = Build(enabled: true, scopes: ["curate:supervised"], subject: Curator, principalPresent: true);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");

        // Act
        var result = await sut.GetById(req.Object, item.Id, req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(DisplayName =
        "A submitter reads their own staged item, so they can follow what they submitted.")]
    public async Task submitter_gets_their_own_item()
    {
        // Arrange
        var item = StagedFor(Submitter);
        SetupGet(item);
        var sut = Build(enabled: true, scopes: ["submit"], subject: Submitter, principalPresent: true);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");

        // Act
        var result = await sut.GetById(req.Object, item.Id, req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact(DisplayName =
        "A submitter asking for another subject's staged item gets 404, not 403, so the item's existence is not revealed.")]
    public async Task submitter_gets_not_found_for_another_subjects_item()
    {
        // Arrange
        var item = StagedFor(OtherSubmitter);
        SetupGet(item);
        var sut = Build(enabled: true, scopes: ["submit"], subject: Submitter, principalPresent: true);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");

        // Act
        var result = await sut.GetById(req.Object, item.Id, req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(DisplayName =
        "A request for an id that has no staged item (never existed or TTL-purged) answers 404.")]
    public async Task unknown_item_returns_not_found()
    {
        // Arrange
        SetupGet(null);
        var sut = Build(enabled: true, scopes: ["curate"], subject: Curator, principalPresent: true);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");

        // Act
        var result = await sut.GetById(req.Object, Guid.NewGuid(), req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(DisplayName =
        "A curator's list with no filters returns every item, because the curator queue is unscoped by default.")]
    public async Task curator_list_defaults_to_every_item()
    {
        // Arrange
        SetupList();
        var sut = Build(enabled: true, scopes: ["curate"], subject: Curator, principalPresent: true);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");
        req.Setup(r => r.Query).Returns(new NameValueCollection());

        // Act
        var result = await sut.List(req.Object, req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.OK);
        _mocker.GetMock<IStagedSubmissionService>().Verify(
            s => s.List(null, null, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A curator's list with mine=true is narrowed to their own subject's items.")]
    public async Task curator_list_mine_true_is_scoped_to_their_subject()
    {
        // Arrange
        SetupList();
        var sut = Build(enabled: true, scopes: ["curate"], subject: Curator, principalPresent: true);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");
        req.Setup(r => r.Query).Returns(QueryOf(("mine", "true")));

        // Act
        var result = await sut.List(req.Object, req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.OK);
        _mocker.GetMock<IStagedSubmissionService>().Verify(
            s => s.List(null, Curator, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A submitter's list is always their own items, because mine is forced on for a submitter with no curator scope.")]
    public async Task submitter_list_is_always_their_own_items()
    {
        // Arrange
        SetupList();
        var sut = Build(enabled: true, scopes: ["submit"], subject: Submitter, principalPresent: true);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");
        req.Setup(r => r.Query).Returns(QueryOf(("mine", "false")));

        // Act
        var result = await sut.List(req.Object, req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.OK);
        _mocker.GetMock<IStagedSubmissionService>().Verify(
            s => s.List(null, Submitter, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A list with a state filter passes that state through to the service, so the queue can show one state.")]
    public async Task list_state_filter_is_passed_through()
    {
        // Arrange
        SetupList();
        var sut = Build(enabled: true, scopes: ["curate"], subject: Curator, principalPresent: true);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");
        req.Setup(r => r.Query).Returns(QueryOf(("state", "staged")));

        // Act
        var result = await sut.List(req.Object, req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.OK);
        _mocker.GetMock<IStagedSubmissionService>().Verify(
            s => s.List(StagedSubmissionState.Staged, null, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A list with an unknown state answers 400 and does not query, so a typo never returns every item.")]
    public async Task list_unknown_state_returns_bad_request()
    {
        // Arrange
        var sut = Build(enabled: true, scopes: ["curate"], subject: Curator, principalPresent: true);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");
        req.Setup(r => r.Query).Returns(QueryOf(("state", "not-a-state")));

        // Act
        var result = await sut.List(req.Object, req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _mocker.GetMock<IStagedSubmissionService>().Verify(
            s => s.List(It.IsAny<StagedSubmissionState?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "A supervise caller (not curate:supervised) reads any subject's staged item, so a supervisor can open an item awaiting review (#1844).")]
    public async Task supervise_caller_gets_another_subjects_item()
    {
        // Arrange
        var item = StagedFor(OtherSubmitter);
        SetupGet(item);
        var sut = Build(enabled: true, scopes: ["supervise"], subject: Curator, principalPresent: true);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");

        // Act
        var result = await sut.GetById(req.Object, item.Id, req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact(DisplayName =
        "A supervise caller's list with no filters returns every item, because the supervisor queue is unscoped like the curator queue (#1844).")]
    public async Task supervise_caller_list_defaults_to_every_item()
    {
        // Arrange
        SetupList();
        var sut = Build(enabled: true, scopes: ["supervise"], subject: Curator, principalPresent: true);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");
        req.Setup(r => r.Query).Returns(new NameValueCollection());

        // Act
        var result = await sut.List(req.Object, req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.OK);
        _mocker.GetMock<IStagedSubmissionService>().Verify(
            s => s.List(null, null, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "With submitStaging off a supervise caller's GET and list still answer 404 and read nothing: only commands ignore the flag (#1844).")]
    public async Task flag_off_supervise_reads_return_not_found()
    {
        // Arrange
        var sut = Build(enabled: false, scopes: ["supervise"], subject: Curator, principalPresent: true);
        var (getReq, _) = HttpTestHelpers.CreateRequestResponse("GET");
        var (listReq, _) = HttpTestHelpers.CreateRequestResponse("GET");

        // Act
        var get = await sut.GetById(getReq.Object, Guid.NewGuid(), getReq.Object.FunctionContext, CancellationToken.None);
        var list = await sut.List(listReq.Object, listReq.Object.FunctionContext, CancellationToken.None);

        // Assert
        get.StatusCode.Should().Be(HttpStatusCode.NotFound);
        list.StatusCode.Should().Be(HttpStatusCode.NotFound);
        _mocker.GetMock<IStagedSubmissionService>().Verify(
            s => s.Get(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _mocker.GetMock<IStagedSubmissionService>().Verify(
            s => s.List(It.IsAny<StagedSubmissionState?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "A caller holding none of the read scopes (an unrelated scope only) is refused (401, the codebase answer for a missing scope) on the staged GET and list routes and nothing is read (#1844).")]
    public async Task caller_without_a_read_scope_is_refused()
    {
        // Arrange
        var sut = Build(enabled: true, scopes: ["unrelated"], subject: Curator, principalPresent: true);
        var (getReq, _) = HttpTestHelpers.CreateRequestResponse("GET");
        var (listReq, _) = HttpTestHelpers.CreateRequestResponse("GET");

        // Act
        var get = await sut.GetById(getReq.Object, Guid.NewGuid(), getReq.Object.FunctionContext, CancellationToken.None);
        var list = await sut.List(listReq.Object, listReq.Object.FunctionContext, CancellationToken.None);

        // Assert
        get.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        list.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        _mocker.GetMock<IStagedSubmissionService>().Verify(
            s => s.Get(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "A caller with curate and curate:supervised discards as their own subject only, not as a curator.")]
    public async Task supervised_curator_discards_without_curator_reach()
    {
        // Arrange
        var id = Guid.NewGuid();
        var sut = Build(enabled: true, scopes: ["curate", "curate:supervised"], subject: Curator, principalPresent: true);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        await sut.Discard(req.WithJsonBody(new StagedSubmissionDiscardRequest { Reason = "no" }), id,
            req.Object.FunctionContext, CancellationToken.None);

        // Assert
        _mocker.GetMock<IStagedSubmissionService>().Verify(
            x => x.Discard(id, "no", It.Is<StagedSubmissionActor>(actor => actor.Subject == Curator && !actor.IsCurator),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    private StagedSubmissionsController Build(bool enabled, string[] scopes, string? subject, bool principalPresent)
    {
        _mocker.Use<Microsoft.Extensions.Logging.ILogger<StagedSubmissionsController>>(
            NullLogger<StagedSubmissionsController>.Instance);
        _mocker.Use(Options.Create(new HostingOptions { UserRoles = [] }));
        _mocker.Use(Options.Create(new SubmitStagingOptions { Enabled = enabled }));

        ClientPrincipal? principal = null;
        if (principalPresent)
        {
            var claims = scopes
                .Select(s => new ClientPrincipalClaim { Type = "permissions", Value = s })
                .ToList();
            if (subject is not null)
            {
                claims.Add(new ClientPrincipalClaim { Type = ClaimTypes.NameIdentifier, Value = subject });
            }

            principal = new ClientPrincipal { Claims = claims };
        }

        _mocker.GetMock<IClientPrincipalFactory>()
            .Setup(f => f.CreateAsync(It.IsAny<HttpRequestData>()))
            .ReturnsAsync(principal);

        _mocker.GetMock<IMemoryProbeOrchestrator>()
            .Setup(m => m.Start(It.IsAny<string>()))
            .Returns(Mock.Of<IMemoryProbeScope>());

        _mocker.GetMock<global::Api.Services.Discovery.IStagedDiscoveryCardReader>()
            .Setup(x => x.Read(It.IsAny<IReadOnlyCollection<RedditPodcastPoster.Models.StagedSubmissions.StagedSubmission>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, global::Api.Dtos.StagedSubmissionDiscoveryDto>());
        return _mocker.CreateInstance<StagedSubmissionsController>();
    }

    private void SetupGet(StagedSubmission? item) =>
        _mocker.GetMock<IStagedSubmissionService>()
            .Setup(s => s.Get(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(item);

    private void SetupList() =>
        _mocker.GetMock<IStagedSubmissionService>()
            .Setup(s => s.List(It.IsAny<StagedSubmissionState?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<StagedSubmission>());

    private static StagedSubmission StagedFor(string subject) => new()
    {
        Id = Guid.NewGuid(),
        SubmittedUrl = new Uri("https://open.spotify.com/show/abc"),
        Submitter = new StagedSubmissionSubmitter { Subject = subject, Permission = "submit" }
    };

    private static NameValueCollection QueryOf(params (string Key, string Value)[] pairs)
    {
        var query = new NameValueCollection();
        foreach (var (key, value) in pairs)
        {
            query[key] = value;
        }

        return query;
    }
}
