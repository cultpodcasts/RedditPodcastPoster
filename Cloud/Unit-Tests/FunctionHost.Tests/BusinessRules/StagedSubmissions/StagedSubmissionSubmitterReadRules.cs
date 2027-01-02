using System.Collections.Specialized;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Api.Configuration;
using Api.Controllers;
using Api.Dtos;
using Api.Factories;
using Azure.Diagnostics;
using FluentAssertions;
using FunctionHost.Tests.Api;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Auth0.Models;
using RedditPodcastPoster.Configuration.Options;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.UrlSubmission.Staging;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.StagedSubmissions;

/// <summary>
/// #1867: the staged read model names who submitted an item (<c>submittedBy</c>) for curators and supervisors only, and the
/// <c>supervise</c> scope reads the staged list and GET. Query only: no write or approve permission changes here.
/// </summary>
public class StagedSubmissionSubmitterReadRules
{
    private const string Submitter = "auth0|submitter-1";
    private readonly AutoMocker _mocker = new();

    private StagedSubmissionsController Build(string? permission, string subject, string? oauthScope = null)
    {
        _mocker.Use<Microsoft.Extensions.Logging.ILogger<StagedSubmissionsController>>(
            NullLogger<StagedSubmissionsController>.Instance);
        _mocker.Use(Options.Create(new HostingOptions { UserRoles = [] }));
        _mocker.Use(Options.Create(new SubmitStagingOptions { Enabled = true }));
        _mocker.Use(Options.Create(new IndexerOptions { ReleasedDaysAgo = 7 }));
        var claims = new List<ClientPrincipalClaim>
        {
            new() { Type = ClaimTypes.NameIdentifier, Value = subject }
        };
        foreach (var granted in (permission ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            claims.Add(new ClientPrincipalClaim { Type = "permissions", Value = granted });
        }

        if (oauthScope is not null)
        {
            claims.Add(new ClientPrincipalClaim { Type = "scope", Value = oauthScope });
        }
        _mocker.GetMock<IClientPrincipalFactory>()
            .Setup(f => f.CreateAsync(It.IsAny<HttpRequestData>()))
            .ReturnsAsync(new ClientPrincipal { Claims = claims });
        _mocker.GetMock<IMemoryProbeOrchestrator>()
            .Setup(m => m.Start(It.IsAny<string>()))
            .Returns(Mock.Of<IMemoryProbeScope>());
        _mocker.GetMock<global::Api.Services.Discovery.IStagedDiscoveryCardReader>()
            .Setup(x => x.Read(It.IsAny<IReadOnlyCollection<RedditPodcastPoster.Models.StagedSubmissions.StagedSubmission>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, global::Api.Dtos.StagedSubmissionDiscoveryDto>());
        return _mocker.CreateInstance<StagedSubmissionsController>();
    }

    private StagedSubmission Item()
    {
        var item = new StagedSubmission
        {
            Id = Guid.NewGuid(),
            SubmittedUrl = new Uri("https://open.spotify.com/show/abc"),
            Submitter = new StagedSubmissionSubmitter
            {
                Subject = Submitter,
                Permission = "submit",
                SupervisorSubjects = ["auth0|sup-1"]
            }
        };
        _mocker.GetMock<IStagedSubmissionService>()
            .Setup(s => s.Get(item.Id, It.IsAny<CancellationToken>())).ReturnsAsync(item);
        _mocker.GetMock<IStagedSubmissionService>()
            .Setup(s => s.List(It.IsAny<StagedSubmissionState?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<StagedSubmission> { item });
        return item;
    }

    private static async Task<JsonDocument> Body(HttpResponseData result)
    {
        result.Body.Position = 0;
        using var reader = new StreamReader(result.Body, leaveOpen: true);
        var text = await reader.ReadToEndAsync();
        return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
    }

    private static async Task<HttpResponseData> Get(StagedSubmissionsController sut, Guid id)
    {
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");
        return await sut.GetById(req.Object, id, req.Object.FunctionContext, CancellationToken.None);
    }

    private static async Task<HttpResponseData> List(StagedSubmissionsController sut)
    {
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");
        req.Setup(r => r.Query).Returns(new NameValueCollection());
        return await sut.List(req.Object, req.Object.FunctionContext, CancellationToken.None);
    }

    [Theory(DisplayName =
        "A curator or supervisor reading a staged item (GET and list) sees submittedBy { subject, permission }, the opaque Auth0 subject and the permission it submitted under, and nothing else about the submitter.")]
    [InlineData("curate")]
    [InlineData("supervise")]
    public async Task privileged_readers_see_submitted_by(string scope)
    {
        // Arrange
        var item = Item();
        var sut = Build(scope, "reader|1");

        // Act
        var got = await Get(sut, item.Id);
        var listed = await List(sut);

        // Assert
        got.StatusCode.Should().Be(HttpStatusCode.OK);
        listed.StatusCode.Should().Be(HttpStatusCode.OK);
        using var single = await Body(got);
        using var list = await Body(listed);
        foreach (var element in new[] { single.RootElement, list.RootElement[0] })
        {
            var by = element.GetProperty("submittedBy");
            by.GetProperty("subject").GetString().Should().Be(Submitter);
            by.GetProperty("permission").GetString().Should().Be("submit");
            by.EnumerateObject().Select(p => p.Name).Should().Equal("subject", "permission");
            element.GetRawText().Should().NotContain("auth0|sup-1");
        }
    }

    [Theory(DisplayName =
        "A supervised curator, whatever else they hold, gets 404 for another subject's item and lists only their own.")]
    [InlineData("curate:supervised")]
    [InlineData("curate curate:supervised")]
    [InlineData("curate:supervised supervise")]
    public async Task supervised_curator_reads_only_their_own(string scopes)
    {
        // Arrange
        var item = Item();
        var sut = Build(scopes, "reader|1");

        // Act
        var got = await Get(sut, item.Id);
        await List(sut);

        // Assert
        got.StatusCode.Should().Be(HttpStatusCode.NotFound);
        _mocker.GetMock<IStagedSubmissionService>().Verify(
            s => s.List(It.IsAny<StagedSubmissionState?>(), "reader|1", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A supervised curator reading their own staged item sees submittedBy.")]
    public async Task supervised_curator_sees_submitted_by_on_their_own_item()
    {
        // Arrange
        var item = Item();
        var sut = Build("curate:supervised", Submitter);

        // Act
        var got = await Get(sut, item.Id);

        // Assert
        using var single = await Body(got);
        single.RootElement.GetProperty("submittedBy").GetProperty("subject").GetString().Should().Be(Submitter);
    }

    [Fact(DisplayName =
        "A Submitter-only caller (scope submit) reading their own item gets no submittedBy at all, on GET and on the list, so the field is only ever a curator or supervisor view.")]
    public async Task submitter_only_gets_no_submitted_by()
    {
        // Arrange
        var item = Item();
        var sut = Build("submit", Submitter);

        // Act
        var got = await Get(sut, item.Id);
        var listed = await List(sut);

        // Assert
        got.StatusCode.Should().Be(HttpStatusCode.OK);
        using var single = await Body(got);
        using var list = await Body(listed);
        single.RootElement.TryGetProperty("submittedBy", out _).Should().BeFalse();
        list.RootElement[0].TryGetProperty("submittedBy", out _).Should().BeFalse();
        single.RootElement.GetRawText().Should().NotContain(Submitter);
    }

    [Fact(DisplayName =
        "A Submitter-only caller never receives another subject's submitter data: GET of another subject's item is 404 and the response body carries no submitter subject.")]
    public async Task submitter_only_cannot_read_another_subjects_item()
    {
        // Arrange
        var item = Item();
        var sut = Build("submit", "someone|else");

        // Act
        var got = await Get(sut, item.Id);

        // Assert
        got.StatusCode.Should().Be(HttpStatusCode.NotFound);
        using var body = await Body(got);
        body.RootElement.GetRawText().Should().NotContain(Submitter);
    }

    [Fact(DisplayName =
        "The supervise scope lists every staged item (not only its own) and reads any item by id, with the list passing no subject filter to the service.")]
    public async Task supervise_reads_list_and_get_for_any_subject()
    {
        // Arrange
        var item = Item();
        var sut = Build("supervise", "sup|1");

        // Act
        var listed = await List(sut);
        var got = await Get(sut, item.Id);

        // Assert
        listed.StatusCode.Should().Be(HttpStatusCode.OK);
        got.StatusCode.Should().Be(HttpStatusCode.OK);
        _mocker.GetMock<IStagedSubmissionService>().Verify(
            s => s.List(It.IsAny<StagedSubmissionState?>(), null, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "The supervise scope on its own does not widen writes: it cannot discard another subject's item, because discard stays curate, curate:supervised or submit.")]
    public async Task supervise_does_not_widen_discard()
    {
        // Arrange
        var item = Item();
        var sut = Build("supervise", "sup|1");
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await sut.Discard(req.WithJsonBody(new StagedSubmissionDiscardRequest { Reason = "no" }), item.Id, req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized);
        _mocker.GetMock<IStagedSubmissionService>().Verify(
            s => s.Discard(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<StagedSubmissionActor>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Theory(DisplayName =
        "Scope combinations decide the staged read: submit+supervise reads any subject's item and see submittedBy (supervise is a read scope whatever else is held), and a caller with no read scope at all is refused without any submitter data.")]
    [InlineData("submit supervise", HttpStatusCode.OK, true)]
    [InlineData("admin", HttpStatusCode.Unauthorized, false)]
    [InlineData("", HttpStatusCode.Unauthorized, false)]
    public async Task scope_combinations_for_get(string scopes, HttpStatusCode expected, bool seesSubmittedBy)
    {
        // Arrange
        var item = Item();
        var sut = Build(scopes, "reader|1");

        // Act
        var got = await Get(sut, item.Id);
        var listed = await List(sut);

        // Assert
        got.StatusCode.Should().Be(expected);
        listed.StatusCode.Should().Be(expected);
        using var single = await Body(got);
        single.RootElement.GetRawText().Contains("submittedBy").Should().Be(seesSubmittedBy);
        if (!seesSubmittedBy)
        {
            single.RootElement.GetRawText().Should().NotContain(Submitter);
        }
    }

    [Theory(DisplayName =
        "A scope granted only in the space-delimited OAuth scope claim counts: supervise or curate there reads any item with submittedBy, while submit there reads only the caller's own item with no submittedBy.")]
    [InlineData("openid supervise", "reader|1", HttpStatusCode.OK, true)]
    [InlineData("openid curate", "reader|1", HttpStatusCode.OK, true)]
    [InlineData("openid submit", Submitter, HttpStatusCode.OK, false)]
    [InlineData("openid submit", "someone|else", HttpStatusCode.NotFound, false)]
    public async Task oauth_scope_claim_is_honoured(string oauthScope, string subject, HttpStatusCode expected, bool seesSubmittedBy)
    {
        // Arrange
        var item = Item();
        var sut = Build(null, subject, oauthScope);

        // Act
        var got = await Get(sut, item.Id);

        // Assert
        got.StatusCode.Should().Be(expected);
        using var single = await Body(got);
        single.RootElement.TryGetProperty("submittedBy", out _).Should().Be(seesSubmittedBy);
    }
}
