using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Api.Configuration;
using Api.Controllers;
using Api.Dtos;
using Api.Factories;
using AutoFixture;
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
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Staging;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.StagedSubmissions;

/// <summary>POST StagedSubmissions/promote (#2019, Api#353).</summary>
public class StagedSubmissionPromoteRouteRules
{
    private readonly AutoMocker _mocker = new();
    private readonly Fixture _fixture = new();
    private readonly Uri _url;
    private StageOutcome _outcome;

    public StagedSubmissionPromoteRouteRules()
    {
        _url = _fixture.Create<Uri>();
        _outcome = StageOutcome.Staged(_fixture.Create<Guid>(), _fixture.Create<StagedSubmissionGuess>());
        _mocker.GetMock<IStagedSubmissionService>()
            .Setup(x => x.StagePromoted(It.IsAny<Uri>(), It.IsAny<StagedSubmissionSubmitter>(),
                It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _outcome);
        _mocker.GetMock<IMemoryProbeOrchestrator>()
            .Setup(m => m.Start(It.IsAny<string>()))
            .Returns(Mock.Of<IMemoryProbeScope>());
    }

    [Fact(DisplayName =
        "when submitStaging is off, then promote answers 404 to every caller and stages nothing")]
    public async Task promote_is_not_found_with_the_flag_off()
    {
        // Arrange
        var sut = Sut(enabled: false, ["curate"], _fixture.Create<string>());

        // Act
        var (status, _) = await Promote(sut, _url.ToString());

        // Assert
        status.Should().Be(HttpStatusCode.NotFound);
        VerifyNothingStaged();
    }

    [Theory(DisplayName = "only a holder of curate may preview a promote")]
    [InlineData("submit")]
    [InlineData("supervise")]
    [InlineData("read:mcp")]
    public async Task promote_preview_needs_curate(string scope)
    {
        // Arrange
        var sut = Sut(enabled: true, [scope], _fixture.Create<string>());

        // Act
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");
        var response = await sut.PromotePreview(req.Object, new StagedSubmissionPromoteRequest { Url = _url.ToString() },
            req.Object.FunctionContext, CancellationToken.None);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        _mocker.GetMock<IStagedSubmissionService>().VerifyNoOtherCalls();
    }

    [Fact(DisplayName =
        "when a curator previews a signed-out link, then the answer says what it is and what a promote would do, and nothing is staged")]
    public async Task curator_previews_a_promote()
    {
        // Arrange
        var preview = new PromotePreview(PromotePreviewOutcome.NewItem, true, _fixture.Create<string>(),
            _fixture.Create<string>(), _fixture.Create<Uri>());
        _mocker.GetMock<IStagedSubmissionService>()
            .Setup(x => x.PreviewPromoted(It.IsAny<Uri>(), It.IsAny<StagedSubmissionSubmitter>(),
                It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(preview);
        var sut = Sut(enabled: true, ["curate"], _fixture.Create<string>());

        // Act
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");
        var response = await sut.PromotePreview(req.Object, new StagedSubmissionPromoteRequest { Url = _url.ToString() },
            req.Object.FunctionContext, CancellationToken.None);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        _mocker.GetMock<IStagedSubmissionService>().Verify(x => x.StagePromoted(It.IsAny<Uri>(),
            It.IsAny<StagedSubmissionSubmitter>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory(DisplayName = "only a holder of curate may promote: a submitter or a supervisor alone is refused")]
    [InlineData("submit")]
    [InlineData("supervise")]
    [InlineData("curate:supervised")]
    public async Task promote_needs_curate(string scope)
    {
        // Arrange
        var sut = Sut(enabled: true, [scope], _fixture.Create<string>());

        // Act
        var (status, _) = await Promote(sut, _url.ToString());

        // Assert
        status.Should().Be(HttpStatusCode.Unauthorized);
        VerifyNothingStaged();
    }

    [Fact(DisplayName =
        "when a curator promotes, then the item is staged under that subject as not supervised and the answer is the staged id only")]
    public async Task curator_promotes()
    {
        // Arrange
        var subject = _fixture.Create<string>();
        var sut = Sut(enabled: true, ["curate"], subject);

        // Act
        var (status, body) = await Promote(sut, _url.ToString());

        // Assert
        status.Should().Be(HttpStatusCode.OK);
        body.GetProperty("outcome").GetString().Should().Be("Staged");
        body.GetProperty("staged").GetProperty("id").GetGuid().Should().Be(_outcome.StagedSubmissionId!.Value);
        _mocker.GetMock<IStagedSubmissionService>().Verify(x => x.StagePromoted(
            _url,
            It.Is<StagedSubmissionSubmitter>(s => s.Subject == subject && s.Permission == "curate" && !s.Supervised),
            It.IsAny<IndexingContext>(),
            It.Is<SubmitOptions>(o => o.PodcastId == null && o.Parent == null && o.EnforceLanguageGate
                                      && o.MatchOtherServices),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "a promoted link records the curator's display name (#2214)")]
    public async Task promote_records_the_display_name()
    {
        // Arrange
        var name = _fixture.Create<string>();
        var sut = Sut(enabled: true, ["curate"], _fixture.Create<string>(), name);

        // Act
        await Promote(sut, _url.ToString());

        // Assert
        _mocker.GetMock<IStagedSubmissionService>().Verify(x => x.StagePromoted(
            _url,
            It.Is<StagedSubmissionSubmitter>(s => s.DisplayName == name),
            It.IsAny<IndexingContext>(),
            It.IsAny<SubmitOptions>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "a supervised curator's promote only ever stages the link for a supervisor: it is recorded as supervised, which bars any direct commit, and promote commits nothing")]
    public async Task supervised_curator_promote_only_stages_for_a_supervisor()
    {
        // Arrange
        var subject = _fixture.Create<string>();
        var sut = Sut(enabled: true, ["curate", "curate:supervised"], subject);

        // Act
        var (status, body) = await Promote(sut, _url.ToString());

        // Assert
        status.Should().Be(HttpStatusCode.OK);
        body.GetProperty("outcome").GetString().Should().Be("Staged");
        _mocker.GetMock<IStagedSubmissionService>().Verify(x => x.StagePromoted(
            _url,
            It.Is<StagedSubmissionSubmitter>(s =>
                s.Subject == subject && s.Permission == "curate:supervised" && s.Supervised),
            It.IsAny<IndexingContext>(),
            It.IsAny<SubmitOptions>(),
            It.IsAny<CancellationToken>()), Times.Once);
        _mocker.GetMock<IStagedSubmissionCommitter>().VerifyNoOtherCalls();
    }

    [Theory(DisplayName =
        "when the link is already staged, by the caller or anyone else, then promote answers 200 AlreadyStaged with its id")]
    [InlineData(StageOutcomeKind.AlreadyStaged)]
    [InlineData(StageOutcomeKind.StagedByOther)]
    public async Task already_staged_answers_the_existing_id(StageOutcomeKind kind)
    {
        // Arrange
        _outcome = new StageOutcome(kind, _fixture.Create<Guid>(), Guess: _fixture.Create<StagedSubmissionGuess>());
        var sut = Sut(enabled: true, ["curate"], _fixture.Create<string>());

        // Act
        var (status, body) = await Promote(sut, _url.ToString());

        // Assert
        status.Should().Be(HttpStatusCode.OK);
        body.GetProperty("outcome").GetString().Should().Be("AlreadyStaged");
        body.GetProperty("staged").GetProperty("id").GetGuid().Should().Be(_outcome.StagedSubmissionId!.Value);
    }

    [Theory(DisplayName =
        "when nothing is staged, then promote answers the outcome and status that tell the Worker whether to keep the queue row")]
    [InlineData(StageOutcomeKind.AlreadyInCatalogue, HttpStatusCode.OK, "AlreadyInCatalogue")]
    [InlineData(StageOutcomeKind.Rejected, HttpStatusCode.UnprocessableEntity, "Rejected")]
    [InlineData(StageOutcomeKind.Busy, HttpStatusCode.Conflict, "InProgress")]
    public async Task unstaged_outcomes(StageOutcomeKind kind, HttpStatusCode expected, string outcome)
    {
        // Arrange
        _outcome = new StageOutcome(kind);
        var sut = Sut(enabled: true, ["curate"], _fixture.Create<string>());

        // Act
        var (status, body) = await Promote(sut, _url.ToString());

        // Assert
        status.Should().Be(expected);
        body.GetProperty("outcome").GetString().Should().Be(outcome);
        body.TryGetProperty("staged", out _).Should().BeFalse();
    }

    [Theory(DisplayName = "promote needs an absolute http or https url, so anything else is a 400 and nothing is staged")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("ftp://example.com/file")]
    public async Task promote_needs_a_web_url(string? url)
    {
        // Arrange
        var sut = Sut(enabled: true, ["curate"], _fixture.Create<string>());

        // Act
        var (status, _) = await Promote(sut, url);

        // Assert
        status.Should().Be(HttpStatusCode.BadRequest);
        VerifyNothingStaged();
    }

    [Fact(DisplayName = "a curator token with no subject cannot promote, because the item must be attributed")]
    public async Task promote_needs_a_subject()
    {
        // Arrange
        var sut = Sut(enabled: true, ["curate"], subject: null);

        // Act
        var (status, _) = await Promote(sut, _url.ToString());

        // Assert
        status.Should().Be(HttpStatusCode.BadRequest);
        VerifyNothingStaged();
    }

    private StagedSubmissionsController Sut(bool enabled, string[] scopes, string? subject, string? displayName = null)
    {
        _mocker.Use<Microsoft.Extensions.Logging.ILogger<StagedSubmissionsController>>(
            NullLogger<StagedSubmissionsController>.Instance);
        _mocker.Use(Options.Create(new HostingOptions { UserRoles = [] }));
        _mocker.Use(Options.Create(new SubmitStagingOptions { Enabled = enabled }));
        _mocker.Use(Options.Create(new IndexerOptions { ReleasedDaysAgo = 7 }));
        var claims = scopes.Select(s => new ClientPrincipalClaim { Type = "permissions", Value = s }).ToList();
        if (subject is not null)
        {
            claims.Add(new ClientPrincipalClaim { Type = ClaimTypes.NameIdentifier, Value = subject });
        }

        if (displayName is not null)
        {
            claims.Add(new ClientPrincipalClaim
                { Type = global::Api.Services.Discovery.DiscoveryPermissions.DisplayNameClaim, Value = displayName });
        }

        _mocker.GetMock<IClientPrincipalFactory>()
            .Setup(f => f.CreateAsync(It.IsAny<HttpRequestData>()))
            .ReturnsAsync(new ClientPrincipal { Claims = claims });
        _mocker.GetMock<global::Api.Services.Discovery.IStagedDiscoveryCardReader>()
            .Setup(x => x.Read(It.IsAny<IReadOnlyCollection<RedditPodcastPoster.Models.StagedSubmissions.StagedSubmission>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, global::Api.Dtos.StagedSubmissionDiscoveryDto>());
        return _mocker.CreateInstance<StagedSubmissionsController>();
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> Promote(
        StagedSubmissionsController sut, string? url)
    {
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");
        var response = await sut.Promote(req.Object, new StagedSubmissionPromoteRequest { Url = url },
            req.Object.FunctionContext, CancellationToken.None);
        response.Body.Position = 0;
        using var reader = new StreamReader(response.Body);
        var text = await reader.ReadToEndAsync();
        return (response.StatusCode,
            string.IsNullOrWhiteSpace(text) ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    private void VerifyNothingStaged() =>
        _mocker.GetMock<IStagedSubmissionService>().Verify(x => x.StagePromoted(
            It.IsAny<Uri>(), It.IsAny<StagedSubmissionSubmitter>(), It.IsAny<IndexingContext>(),
            It.IsAny<SubmitOptions>(), It.IsAny<CancellationToken>()), Times.Never);
}
