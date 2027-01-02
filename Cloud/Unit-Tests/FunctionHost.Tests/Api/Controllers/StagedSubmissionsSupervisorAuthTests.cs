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
using RedditPodcastPoster.Configuration.Options;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Staging;
using Xunit;
using FunctionHost.Tests.Api;

namespace FunctionHost.Tests.Api.Controllers;

/// <summary>Supervisor approve and return routes (#1685 / S8).</summary>
public class StagedSubmissionsSupervisorAuthTests
{
    private const string ETag = "\"etag-1\"";
    private readonly AutoMocker _mocker = new();

    private StagedSubmissionsController Build(bool enabled, string[] scopes, string? subject)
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

        _mocker.GetMock<IClientPrincipalFactory>()
            .Setup(f => f.CreateAsync(It.IsAny<HttpRequestData>()))
            .ReturnsAsync(new ClientPrincipal { Claims = claims });
        _mocker.GetMock<IMemoryProbeOrchestrator>()
            .Setup(m => m.Start(It.IsAny<string>()))
            .Returns(Mock.Of<IMemoryProbeScope>());
        var committed = StagedCommitOutcome.Of(StagedCommitOutcomeKind.Committed);
        _mocker.GetMock<IStagedSubmissionCommitter>()
            .Setup(c => c.ApproveSupervisorReview(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<bool>(),
                It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(committed);
        _mocker.GetMock<IStagedSubmissionCommitter>()
            .Setup(c => c.ReturnSupervisorReview(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<bool>(),
                It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(StagedCommitOutcome.Of(StagedCommitOutcomeKind.Returned));
        _mocker.GetMock<global::Api.Services.Discovery.IStagedDiscoveryCardReader>()
            .Setup(x => x.Read(It.IsAny<IReadOnlyCollection<RedditPodcastPoster.Models.StagedSubmissions.StagedSubmission>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, global::Api.Dtos.StagedSubmissionDiscoveryDto>());
        return _mocker.CreateInstance<StagedSubmissionsController>();
    }

    private static Mock<HttpRequestData> Request(bool ifMatch = true)
    {
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");
        var headers = new HttpHeadersCollection();
        if (ifMatch)
        {
            headers.Add("If-Match", ETag);
        }

        req.Setup(r => r.Headers).Returns(headers);
        return req;
    }

    private void VerifyNothingDecided()
    {
        _mocker.GetMock<IStagedSubmissionCommitter>().Verify(c => c.ApproveSupervisorReview(It.IsAny<Guid>(),
            It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _mocker.GetMock<IStagedSubmissionCommitter>().Verify(c => c.ReturnSupervisorReview(It.IsAny<Guid>(),
            It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "With submitStaging off, approve and return answer 404 to every caller and decide nothing.")]
    public async Task flag_off_is_not_found()
    {
        // Arrange
        var sut = Build(false, ["supervise"], "sup|1");
        var req = Request();

        // Act
        var approve = await sut.Approve(req.Object, Guid.NewGuid(), req.Object.FunctionContext, CancellationToken.None);
        var back = await sut.Return(req.Object, Guid.NewGuid(), new StagedSubmissionDiscardRequest { Reason = "r" },
            req.Object.FunctionContext, CancellationToken.None);

        // Assert
        approve.StatusCode.Should().Be(HttpStatusCode.NotFound);
        back.StatusCode.Should().Be(HttpStatusCode.NotFound);
        VerifyNothingDecided();
    }

    [Theory(DisplayName =
        "Only a supervisor (supervise or admin) may approve: a plain curator, a submitter, and a curate:supervised caller even holding supervise are refused and nothing is committed.")]
    [InlineData("curate")]
    [InlineData("submit")]
    [InlineData("curate:supervised", "supervise")]
    [InlineData("curate:supervised", "admin")]
    public async Task non_supervisor_cannot_approve(params string[] scopes)
    {
        // Arrange
        var sut = Build(true, scopes, "other|2");
        var req = Request();

        // Act
        var result = await sut.Approve(req.Object, Guid.NewGuid(), req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        VerifyNothingDecided();
    }

    [Theory(DisplayName =
        "A supervisor or admin approves an item with its ETag: the committer runs once as that subject and the answer is 202.")]
    [InlineData("supervise")]
    [InlineData("admin")]
    public async Task supervisor_approves(string scope)
    {
        // Arrange
        var sut = Build(true, [scope], "sup|1");
        var req = Request();
        var id = Guid.NewGuid();

        // Act
        var result = await sut.Approve(req.Object, id, req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Accepted);
        _mocker.GetMock<IStagedSubmissionCommitter>().Verify(c => c.ApproveSupervisorReview(id, ETag, "sup|1", It.IsAny<bool>(),
            It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "An approve without If-Match answers 428 and commits nothing, because the supervisor must name the ETag they saw.")]
    public async Task approve_without_if_match_is_428()
    {
        // Arrange
        var sut = Build(true, ["supervise"], "sup|1");
        var req = Request(ifMatch: false);

        // Act
        var result = await sut.Approve(req.Object, Guid.NewGuid(), req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.PreconditionRequired);
        VerifyNothingDecided();
    }

    [Theory(DisplayName =
        "Only a supervisor (supervise or admin) may return an item: a plain curator, a submitter, and a curate:supervised caller even holding supervise are refused and nothing is returned.")]
    [InlineData("curate")]
    [InlineData("submit")]
    [InlineData("curate:supervised", "supervise")]
    [InlineData("curate:supervised", "admin")]
    public async Task non_supervisor_cannot_return(params string[] scopes)
    {
        // Arrange
        var sut = Build(true, scopes, "other|2");
        var req = Request();

        // Act
        var result = await sut.Return(req.Object, Guid.NewGuid(),
            new StagedSubmissionDiscardRequest { Reason = "wrong parent" }, req.Object.FunctionContext,
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        VerifyNothingDecided();
    }

    [Fact(DisplayName =
        "A return without If-Match answers 428 and returns nothing, because the supervisor must name the ETag they saw.")]
    public async Task return_without_if_match_is_428()
    {
        // Arrange
        var sut = Build(true, ["supervise"], "sup|1");
        var req = Request(ifMatch: false);

        // Act
        var result = await sut.Return(req.Object, Guid.NewGuid(),
            new StagedSubmissionDiscardRequest { Reason = "wrong parent" }, req.Object.FunctionContext,
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.PreconditionRequired);
        VerifyNothingDecided();
    }

    [Fact(DisplayName =
        "A return with a blank reason answers 400 and returns nothing.")]
    public async Task return_with_blank_reason_is_400()
    {
        // Arrange
        var sut = Build(true, ["supervise"], "sup|1");
        var req = Request();

        // Act
        var result = await sut.Return(req.Object, Guid.NewGuid(), new StagedSubmissionDiscardRequest { Reason = " " },
            req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        VerifyNothingDecided();
    }

    [Fact(DisplayName =
        "A supervisor returns an item with its ETag and a reason: the committer returns it once as that subject with that reason and the answer is 202.")]
    public async Task supervisor_returns_with_reason()
    {
        // Arrange
        var sut = Build(true, ["supervise"], "sup|1");
        var req = Request();
        var id = Guid.NewGuid();

        // Act
        var result = await sut.Return(req.Object, id, new StagedSubmissionDiscardRequest { Reason = "wrong parent" },
            req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Accepted);
        _mocker.GetMock<IStagedSubmissionCommitter>().Verify(c => c.ReturnSupervisorReview(id, ETag, "sup|1", It.IsAny<bool>(),
            "wrong parent", It.IsAny<CancellationToken>()), Times.Once);
    }
}
