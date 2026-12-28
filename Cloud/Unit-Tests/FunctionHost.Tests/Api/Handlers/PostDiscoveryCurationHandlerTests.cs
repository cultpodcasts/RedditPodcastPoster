using System.Net;
using System.Security.Claims;
using System.Text.Json;
using AutoFixture;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.UrlSubmission.Staging;
using Api.Handlers;
using Api.Handlers.Discovery;
using Api.Models;
using Api.Services.Discovery;
using RedditPodcastPoster.Auth0.Models;
using Xunit;

namespace FunctionHost.Tests.Api.Handlers;

public class PostDiscoveryCurationHandlerTests
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private DiscoverySubmissionHoldResult _holdResult = new(DiscoverySubmissionHoldStatus.Failed);
    private DiscoveryCurationSubmitResult _submitResult = new(DiscoveryCurationSubmitStatus.Failed);

    public PostDiscoveryCurationHandlerTests()
    {
        _mocker.Use(Options.Create(new SubmitStagingOptions()));
        _mocker.GetMock<IDiscoverySubmissionHoldService>()
            .Setup(s => s.HoldAsync(It.IsAny<DiscoverySubmitRequest>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _holdResult);
        _mocker.GetMock<IDiscoveryCurationSubmitService>()
            .Setup(s => s.SubmitAsync(It.IsAny<DiscoverySubmitRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _submitResult);
    }

    [Fact(DisplayName =
        "When a curate:supervised caller submits, the submit is held: 202 with the submission id and Pending status, and nothing is applied, because supervised work needs supervisor review first.")]
    public async Task supervised_submit_is_held_not_applied()
    {
        // Arrange
        var subject = _fixture.Create<string>();
        var submissionId = _fixture.Create<Guid>();
        _holdResult = new DiscoverySubmissionHoldResult(DiscoverySubmissionHoldStatus.Held, submissionId);
        var sut = _mocker.CreateInstance<PostDiscoveryCurationHandler>();

        // Act
        var result = await sut.Handle(Context(subject, "curate", "curate:supervised"), new DiscoverySubmitRequest(),
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var body = await ReadJson(result);
        body.GetProperty("submissionId").GetGuid().Should().Be(submissionId);
        body.GetProperty("status").GetString().Should().Be("Pending");
        _mocker.GetMock<IDiscoverySubmissionHoldService>().Verify(
            s => s.HoldAsync(It.IsAny<DiscoverySubmitRequest>(), subject, It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()), Times.Once);
        _mocker.GetMock<IDiscoveryCurationSubmitService>().Verify(
            s => s.SubmitAsync(It.IsAny<DiscoverySubmitRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "With submitStaging on, a curate:supervised submit goes straight to staging with the submitter's named supervisors, and no held submission is made.")]
    public async Task supervised_submit_with_staging_on_is_staged()
    {
        // Arrange
        _mocker.Use(Options.Create(new SubmitStagingOptions { Enabled = true }));
        var subject = _fixture.Create<string>();
        DiscoverySubmitRequest? seen = null;
        _mocker.GetMock<IDiscoveryCurationSubmitService>()
            .Setup(s => s.StageSupervisedAsync(It.IsAny<DiscoverySubmitRequest>(), It.IsAny<CancellationToken>()))
            .Callback<DiscoverySubmitRequest, CancellationToken>((request, _) => seen = request)
            .ReturnsAsync(new DiscoveryCurationSubmitResult(DiscoveryCurationSubmitStatus.Failed));
        var sut = _mocker.CreateInstance<PostDiscoveryCurationHandler>();

        // Act
        await sut.Handle(Context(subject, "curate", "curate:supervised"), new DiscoverySubmitRequest(),
            CancellationToken.None);

        // Assert
        seen!.StagingSubmitter!.Subject.Should().Be(subject);
        seen.StagingSubmitter.Supervised.Should().BeTrue();
        _mocker.GetMock<IDiscoverySubmissionHoldService>().Verify(
            s => s.HoldAsync(It.IsAny<DiscoverySubmitRequest>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "A curate caller's submit carries the caller as the staging submitter (subject and curate permission), so a staged discovery item is attributed to them (S9, #1686).")]
    public async Task curate_submit_carries_the_staging_submitter()
    {
        // Arrange
        var subject = _fixture.Create<string>();
        _submitResult = new DiscoveryCurationSubmitResult(DiscoveryCurationSubmitStatus.Failed);
        DiscoverySubmitRequest? seen = null;
        _mocker.GetMock<IDiscoveryCurationSubmitService>()
            .Setup(s => s.SubmitAsync(It.IsAny<DiscoverySubmitRequest>(), It.IsAny<CancellationToken>()))
            .Callback<DiscoverySubmitRequest, CancellationToken>((request, _) => seen = request)
            .ReturnsAsync(() => _submitResult);
        var sut = _mocker.CreateInstance<PostDiscoveryCurationHandler>();

        // Act
        await sut.Handle(Context(subject, "curate"), new DiscoverySubmitRequest(), CancellationToken.None);

        // Assert
        seen!.StagingSubmitter.Should().NotBeNull();
        seen.StagingSubmitter!.Subject.Should().Be(subject);
        seen.StagingSubmitter.Permission.Should().Be("curate");
    }

    [Theory(DisplayName =
        "INVARIANT: A curate:supervised caller can never reach the apply path that marks reports Processed, even when also holding curate, because only a supervisor may promote reports.")]
    [InlineData("curate:supervised")]
    [InlineData("curate", "curate:supervised")]
    [InlineData("curate:supervised", "curate", "admin")]
    public async Task supervised_caller_never_applies(params string[] permissions)
    {
        // Arrange
        _holdResult = new DiscoverySubmissionHoldResult(DiscoverySubmissionHoldStatus.Conflict);
        var sut = _mocker.CreateInstance<PostDiscoveryCurationHandler>();

        // Act
        await sut.Handle(Context(_fixture.Create<string>(), permissions), new DiscoverySubmitRequest(),
            CancellationToken.None);

        // Assert
        _mocker.GetMock<IDiscoveryCurationSubmitService>().Verify(
            s => s.SubmitAsync(It.IsAny<DiscoverySubmitRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "When a supervised submit names a report that is not curatable, the handler returns 409, because the report is already held or processed.")]
    public async Task supervised_submit_conflict_returns_409()
    {
        // Arrange
        _holdResult = new DiscoverySubmissionHoldResult(DiscoverySubmissionHoldStatus.Conflict,
            UnavailableDocumentIds: [_fixture.Create<Guid>()]);
        var sut = _mocker.CreateInstance<PostDiscoveryCurationHandler>();

        // Act
        var result = await sut.Handle(Context(_fixture.Create<string>(), "curate:supervised"),
            new DiscoverySubmitRequest(), CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact(DisplayName =
        "When a supervised submit names result ids outside its reports, the handler returns 400, because the request itself is invalid and nothing was held.")]
    public async Task supervised_submit_unknown_results_returns_400()
    {
        // Arrange
        _holdResult = new DiscoverySubmissionHoldResult(DiscoverySubmissionHoldStatus.InvalidResultIds,
            UnknownResultIds: [_fixture.Create<Guid>()]);
        var sut = _mocker.CreateInstance<PostDiscoveryCurationHandler>();

        // Act
        var result = await sut.Handle(Context(_fixture.Create<string>(), "curate", "curate:supervised"),
            new DiscoverySubmitRequest(), CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact(DisplayName =
        "When an unsupervised curator selects a film that holds a different link, the handler returns 409 with the outcome carrying the conflicting link, because a film holds one link per service (#1909).")]
    public async Task film_link_conflict_returns_409_with_the_link()
    {
        // Arrange
        var message = _fixture.Create<string>();
        _submitResult = new DiscoveryCurationSubmitResult(
            DiscoveryCurationSubmitStatus.KindTargetConflict,
            new DiscoverySubmitOutcome(
                "KindTargetConflict", true,
                [new DiscoverySubmitItemOutcome(_fixture.Create<Guid>(), null, null, "KindTargetConflict", message)],
                new RedditPodcastPoster.EntitySearchIndexer.Models.EntitySearchIndexerResponse(),
                Conflict: DiscoverySubmitConflicts.KindTargetConflict));
        var sut = _mocker.CreateInstance<PostDiscoveryCurationHandler>();

        // Act
        var result = await sut.Handle(Context(_fixture.Create<string>(), "curate"), new DiscoverySubmitRequest(),
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var body = await ReadJson(result);
        body.ToString().Should().Contain(message);
        body.GetProperty("conflict").GetString().Should().Be("KindTargetConflict");
        body.TryGetProperty("documentIds", out _).Should().BeFalse();
    }

    [Fact(DisplayName =
        "When the reports cannot be claimed, the 409 carries documentIds and no conflict discriminator, so a client never reads it as an item conflict (#1920).")]
    public async Task unavailable_reports_409_has_no_conflict_discriminator()
    {
        // Arrange
        var documentId = _fixture.Create<Guid>();
        _submitResult = new DiscoveryCurationSubmitResult(DiscoveryCurationSubmitStatus.Conflict,
            UnavailableDocumentIds: [documentId]);
        var sut = _mocker.CreateInstance<PostDiscoveryCurationHandler>();

        // Act
        var result = await sut.Handle(Context(_fixture.Create<string>(), "curate"), new DiscoverySubmitRequest(),
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var body = await ReadJson(result);
        body.GetProperty("documentIds")[0].GetGuid().Should().Be(documentId);
        body.TryGetProperty("conflict", out _).Should().BeFalse();
    }

    [Fact(DisplayName =
        "When a submit succeeds, the outcome omits the conflict discriminator, so the response is unchanged for existing clients (#1920).")]
    public async Task successful_outcome_omits_the_conflict_discriminator()
    {
        // Arrange
        _submitResult = new DiscoveryCurationSubmitResult(DiscoveryCurationSubmitStatus.Ok,
            new DiscoverySubmitOutcome("Success", false, [], new RedditPodcastPoster.EntitySearchIndexer.Models.EntitySearchIndexerResponse()));
        var sut = _mocker.CreateInstance<PostDiscoveryCurationHandler>();

        // Act
        var result = await sut.Handle(Context(_fixture.Create<string>(), "curate"), new DiscoverySubmitRequest(),
            CancellationToken.None);

        // Assert
        var body = await ReadJson(result);
        body.TryGetProperty("conflict", out _).Should().BeFalse();
    }

    [Fact(DisplayName =
        "When an unsupervised curator submits, the submit is applied directly as before and never held.")]
    public async Task unsupervised_submit_is_applied()
    {
        // Arrange
        _submitResult = new DiscoveryCurationSubmitResult(DiscoveryCurationSubmitStatus.Ok,
            new DiscoverySubmitOutcome("Success", false, [], new RedditPodcastPoster.EntitySearchIndexer.Models.EntitySearchIndexerResponse()));
        var sut = _mocker.CreateInstance<PostDiscoveryCurationHandler>();

        // Act
        var result = await sut.Handle(Context(_fixture.Create<string>(), "curate"), new DiscoverySubmitRequest(),
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.OK);
        _mocker.GetMock<IDiscoverySubmissionHoldService>().Verify(
            s => s.HoldAsync(It.IsAny<DiscoverySubmitRequest>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "When an unsupervised curator submits a report awaiting supervisor review, the handler returns 409, because held reports must not be curated by anyone else.")]
    public async Task unsupervised_submit_of_held_report_returns_409()
    {
        // Arrange
        _submitResult = new DiscoveryCurationSubmitResult(DiscoveryCurationSubmitStatus.Conflict);
        var sut = _mocker.CreateInstance<PostDiscoveryCurationHandler>();

        // Act
        var result = await sut.Handle(Context(_fixture.Create<string>(), "curate"), new DiscoverySubmitRequest(),
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    private static IHandlerContext Context(string subject, params string[] permissions)
    {
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");
        var principal = new ClientPrincipal
        {
            Claims = permissions.Select(p => new ClientPrincipalClaim { Type = "permissions", Value = p })
                .Append(new ClientPrincipalClaim { Type = ClaimTypes.NameIdentifier, Value = subject })
                .ToArray()
        };
        return new HandlerContext(req.Object, principal);
    }

    [Fact(DisplayName =
        "A supervised submit 409 writes a DiscoveryUnavailableReportsResponse DTO (camelCase documentIds), not an anonymous object.")]
    public async Task supervised_conflict_body_is_dto()
    {
        // Arrange
        var documentIds = _fixture.CreateMany<Guid>().ToArray();
        _holdResult = new DiscoverySubmissionHoldResult(DiscoverySubmissionHoldStatus.Conflict,
            UnavailableDocumentIds: documentIds);
        var ctx = BodyCapturingContext();
        var sut = _mocker.CreateInstance<PostDiscoveryCurationHandler>();

        // Act
        await sut.Handle(ctx.Object, new DiscoverySubmitRequest(), CancellationToken.None);

        // Assert
        ctx.Verify(x => x.Conflict(It.Is<global::Api.Dtos.DiscoveryUnavailableReportsResponse>(b =>
            b.DocumentIds.SequenceEqual(documentIds)), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A supervised submit 400 for unknown result ids writes a DiscoveryUnknownResultIdsResponse DTO (camelCase resultIds), not an anonymous object.")]
    public async Task supervised_unknown_results_body_is_dto()
    {
        // Arrange
        var resultIds = _fixture.CreateMany<Guid>().ToArray();
        _holdResult = new DiscoverySubmissionHoldResult(DiscoverySubmissionHoldStatus.InvalidResultIds,
            UnknownResultIds: resultIds);
        var ctx = BodyCapturingContext();
        var sut = _mocker.CreateInstance<PostDiscoveryCurationHandler>();

        // Act
        await sut.Handle(ctx.Object, new DiscoverySubmitRequest(), CancellationToken.None);

        // Assert
        ctx.Verify(x => x.BadRequest(It.Is<global::Api.Dtos.DiscoveryUnknownResultIdsResponse>(b =>
            b.ResultIds.SequenceEqual(resultIds)), It.IsAny<CancellationToken>()), Times.Once);
    }

    private Mock<IHandlerContext> BodyCapturingContext()
    {
        var ctx = _mocker.GetMock<IHandlerContext>();
        ctx.Setup(x => x.HasScope("curate:supervised")).Returns(true);
        ctx.SetupGet(x => x.Subject).Returns(_fixture.Create<string>());
        ctx.Setup(x => x.ClaimValues(It.IsAny<string>())).Returns([]);
        return ctx;
    }

    private static async Task<JsonElement> ReadJson(Microsoft.Azure.Functions.Worker.Http.HttpResponseData response)
    {
        response.Body.Position = 0;
        using var reader = new StreamReader(response.Body, leaveOpen: true);
        return JsonDocument.Parse(await reader.ReadToEndAsync()).RootElement.Clone();
    }
}
