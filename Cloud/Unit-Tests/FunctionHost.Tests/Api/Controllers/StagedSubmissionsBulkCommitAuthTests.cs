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
using Api.Factories;
using Azure.Diagnostics;
using RedditPodcastPoster.Auth0.Models;
using RedditPodcastPoster.Configuration.Options;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Staging;
using Xunit;
using FunctionHost.Tests.Api;

namespace FunctionHost.Tests.Api.Controllers;

public class StagedSubmissionsBulkCommitAuthTests
{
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
        _mocker.GetMock<IStagedSubmissionBulkCommitter>()
            .Setup(b => b.CommitHighConfidence(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        return _mocker.CreateInstance<StagedSubmissionsController>();
    }

    private void VerifyNothingCommitted() =>
        _mocker.GetMock<IStagedSubmissionBulkCommitter>().Verify(
            b => b.CommitHighConfidence(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()),
            Times.Never);

    [Fact(DisplayName =
        "When submitStaging is off, the bulk commit route answers 404 and commits nothing, so it is invisible.")]
    public async Task flag_off_is_not_found()
    {
        // Arrange
        var sut = Build(enabled: false, scopes: ["curate"], subject: "curator|1");
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await sut.CommitHighConfidence(req.Object, req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.NotFound);
        VerifyNothingCommitted();
    }

    [Theory(DisplayName =
        "Only a full curator may bulk-commit: a supervised curator or a submitter is refused and nothing is committed.")]
    [InlineData("curate:supervised")]
    [InlineData("submit")]
    public async Task non_curator_is_refused(string scope)
    {
        // Arrange
        var sut = Build(enabled: true, scopes: [scope], subject: "other|2");
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await sut.CommitHighConfidence(req.Object, req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        VerifyNothingCommitted();
    }

    [Fact(DisplayName =
        "A curator's bulk commit runs the bulk committer once as that curator and answers 200.")]
    public async Task curator_runs_the_bulk_commit()
    {
        // Arrange
        var sut = Build(enabled: true, scopes: ["curate"], subject: "curator|1");
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await sut.CommitHighConfidence(req.Object, req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.OK);
        _mocker.GetMock<IStagedSubmissionBulkCommitter>().Verify(
            b => b.CommitHighConfidence("curator|1", false, false, It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "A committed bulk row carries the kind, parent id, child id and whether the parent was created, and a skipped row carries none of them (#2340).")]
    public void committed_row_carries_the_ids_of_what_was_added()
    {
        // Arrange
        var parentId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        var committed = new StagedBulkCommitItem(Guid.NewGuid(), true, new StagedCommitOutcome(
            StagedCommitOutcomeKind.Committed, RedditPodcastPoster.Models.ContentKinds.ContentKind.Episode, parentId,
            childId, ParentCreated: true));
        var skipped = new StagedBulkCommitItem(Guid.NewGuid(), false, SkippedReason: "left");

        // Act
        var added = global::Api.Dtos.StagedSubmissionBulkCommitItemDto.From(committed);
        var left = global::Api.Dtos.StagedSubmissionBulkCommitItemDto.From(skipped);

        // Assert
        added.ParentId.Should().Be(parentId);
        added.ChildId.Should().Be(childId);
        added.Kind.Should().Be("Episode");
        added.ParentCreated.Should().BeTrue();
        left.Kind.Should().BeNull();
        left.ParentId.Should().BeNull();
        left.ChildId.Should().BeNull();
        left.ParentCreated.Should().BeNull();
    }

    [Theory(DisplayName =
        "The bulk commit tells the committer whether the curator also supervises or is an admin, so it can include the picks they may create (#2334).")]
    [InlineData("supervise", true, false)]
    [InlineData("admin", true, true)]
    public async Task supervising_curator_is_passed_on(string scope, bool supervises, bool admin)
    {
        // Arrange
        var sut = Build(enabled: true, scopes: ["curate", scope], subject: "curator|1");
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        await sut.CommitHighConfidence(req.Object, req.Object.FunctionContext, CancellationToken.None);

        // Assert
        _mocker.GetMock<IStagedSubmissionBulkCommitter>().Verify(
            b => b.CommitHighConfidence("curator|1", supervises, admin, It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }
}
