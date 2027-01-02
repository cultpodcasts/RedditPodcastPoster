using System.Net;
using System.Security.Claims;
using System.Text.Json;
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
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Staging;
using Xunit;
using FunctionHost.Tests.Api;

namespace FunctionHost.Tests.Api.Controllers;

/// <summary>Supervisor bulk approve route (#1802, slice B of #1686).</summary>
public class StagedSubmissionsBulkApproveAuthTests
{
    private readonly AutoMocker _mocker = new();
    private IReadOnlyList<StagedBulkApproveRequestItem>? _approved;

    private StagedSubmissionsController Build(bool enabled, string[] scopes, string? subject,
        IReadOnlyList<StagedBulkApproveItem>? answer = null)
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
            .Setup(b => b.ApproveSupervisorReviews(It.IsAny<string>(), It.IsAny<bool>(),
                It.IsAny<IReadOnlyList<StagedBulkApproveRequestItem>>(), It.IsAny<IndexingContext>(),
                It.IsAny<CancellationToken>()))
            .Returns((string _, bool _, IReadOnlyList<StagedBulkApproveRequestItem> items, IndexingContext _,
                CancellationToken _) =>
            {
                _approved = items;
                return Task.FromResult(answer ?? items
                    .Select(i => new StagedBulkApproveItem(i.Id, StagedCommitOutcome.Of(StagedCommitOutcomeKind.Committed)))
                    .ToArray());
            });
        _mocker.GetMock<global::Api.Services.Discovery.IStagedDiscoveryCardReader>()
            .Setup(x => x.Read(It.IsAny<IReadOnlyCollection<RedditPodcastPoster.Models.StagedSubmissions.StagedSubmission>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, global::Api.Dtos.StagedSubmissionDiscoveryDto>());
        return _mocker.CreateInstance<StagedSubmissionsController>();
    }

    private static StagedSubmissionBulkApproveRequest Body(int count) => new()
    {
        Items = Enumerable.Range(0, count)
            .Select(_ => new StagedSubmissionBulkApproveRequestItem { Id = Guid.NewGuid(), ETag = "\"e\"" })
            .ToArray()
    };

    private static Task<HttpResponseData> Call(StagedSubmissionsController sut, StagedSubmissionBulkApproveRequest body)
    {
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");
        return sut.BulkApprove(req.Object, body, req.Object.FunctionContext, CancellationToken.None);
    }

    private void VerifyNothingApproved() =>
        _mocker.GetMock<IStagedSubmissionBulkCommitter>().Verify(
            b => b.ApproveSupervisorReviews(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<IReadOnlyList<StagedBulkApproveRequestItem>>(),
                It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()),
            Times.Never);

    private static async Task<JsonDocument> ReadBody(HttpResponseData result)
    {
        result.Body.Position = 0;
        using var reader = new StreamReader(result.Body, leaveOpen: true);
        return JsonDocument.Parse(await reader.ReadToEndAsync());
    }

    [Fact(DisplayName =
        "With submitStaging off, the bulk approve route answers 404 to every caller and approves nothing, so it is invisible.")]
    public async Task flag_off_is_not_found()
    {
        // Arrange
        var sut = Build(false, ["supervise"], "sup|1");
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await sut.BulkApprove(req.Object, Body(1), req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.NotFound);
        VerifyNothingApproved();
    }

    [Theory(DisplayName =
        "Only a supervisor (supervise or admin) may bulk approve: a plain curator, a submitter, and a curate:supervised caller even holding supervise or admin are refused and nothing is approved.")]
    [InlineData("curate")]
    [InlineData("submit")]
    [InlineData("curate:supervised", "supervise")]
    [InlineData("curate:supervised", "admin")]
    public async Task non_supervisor_cannot_bulk_approve(params string[] scopes)
    {
        // Arrange
        var sut = Build(true, scopes, "other|2");
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await sut.BulkApprove(req.Object, Body(1), req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        VerifyNothingApproved();
    }

    [Fact(DisplayName =
        "A supervisor with no subject cannot bulk approve, because the approval would have no recorded approver.")]
    public async Task supervisor_without_subject_is_refused()
    {
        // Arrange
        var sut = Build(true, ["supervise"], null);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await sut.BulkApprove(req.Object, Body(1), req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        VerifyNothingApproved();
    }

    [Theory(DisplayName =
        "A supervisor or admin bulk approves: the bulk committer runs once as that subject with each item's id and ETag, and the answer is 200 (the outcomes are per item).")]
    [InlineData("supervise")]
    [InlineData("admin")]
    public async Task supervisor_bulk_approves(string scope)
    {
        // Arrange
        var sut = Build(true, [scope], "sup|1");
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");
        var body = Body(2);

        // Act
        var result = await sut.BulkApprove(req.Object, body, req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.OK);
        _mocker.GetMock<IStagedSubmissionBulkCommitter>().Verify(
            b => b.ApproveSupervisorReviews("sup|1", It.IsAny<bool>(), It.IsAny<IReadOnlyList<StagedBulkApproveRequestItem>>(),
                It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()),
            Times.Once);
        _approved!.Select(i => (i.Id, i.ETag)).Should().Equal(body.Items!.Select(i => (i.Id, i.ETag)));
    }

    [Theory(DisplayName =
        "A missing body, an empty list or a list holding a null entry answers 400 and approves nothing.")]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task bad_body_is_400(int shape)
    {
        // Arrange
        var sut = Build(true, ["supervise"], "sup|1");
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");
        StagedSubmissionBulkApproveRequest? body = shape switch
        {
            0 => null,
            1 => new StagedSubmissionBulkApproveRequest { Items = [] },
            _ => new StagedSubmissionBulkApproveRequest { Items = [null!] }
        };

        // Act
        var result = await sut.BulkApprove(req.Object, body, req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        VerifyNothingApproved();
    }

    [Fact(DisplayName =
        "More than MaxPerCall distinct items answers 400 and approves nothing, but exactly MaxPerCall is accepted; duplicate ids do not count twice toward the cap.")]
    public async Task over_cap_is_400_and_the_cap_counts_distinct_ids()
    {
        // Arrange
        var sut = Build(true, ["supervise"], "sup|1");
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");
        var cap = StagedSubmissionBulkCommitter.MaxPerCall;
        var atCapItems = Body(cap).Items!;
        var duplicated = new StagedSubmissionBulkApproveRequest
        {
            Items = [.. atCapItems, new StagedSubmissionBulkApproveRequestItem { Id = atCapItems[0].Id, ETag = "\"e\"" }]
        };

        // Act
        var over = await Call(sut, Body(cap + 1));
        VerifyNothingApproved();
        var atCap = await Call(sut, Body(cap));
        var withDuplicate = await Call(sut, duplicated);

        // Assert
        over.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        atCap.StatusCode.Should().Be(HttpStatusCode.OK);
        withDuplicate.StatusCode.Should().Be(HttpStatusCode.OK, "a repeated id adds no distinct item");
    }

    [Fact(DisplayName =
        "The answer is a command outcome, never the read model: one result per item with its approve outcome, the ids written and every per-URL outcome, plus the committed count, and no staged-document fields.")]
    public async Task answer_carries_outcomes_and_not_the_read_model()
    {
        // Arrange
        var committedId = Guid.NewGuid();
        var staleId = Guid.NewGuid();
        var parentId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        var sut = Build(true, ["supervise"], "sup|1", [
            new StagedBulkApproveItem(committedId, new StagedCommitOutcome(StagedCommitOutcomeKind.Committed,
                ContentKind.Episode, parentId, childId, true, Urls:
                [
                    new StagedSubmissionCommitUrl
                        { Url = "https://example.test/apple", Outcome = StagedSubmissionUrlOutcome.Attached },
                    new StagedSubmissionCommitUrl
                    {
                        Url = "https://example.test/yt", Outcome = StagedSubmissionUrlOutcome.Conflict, Message = "synthetic"
                    }
                ])),
            new StagedBulkApproveItem(staleId, StagedCommitOutcome.Of(StagedCommitOutcomeKind.Conflict))
        ]);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await sut.BulkApprove(req.Object, Body(2), req.Object.FunctionContext, CancellationToken.None);

        // Assert
        using var json = await ReadBody(result);
        var root = json.RootElement;
        root.GetProperty("committed").GetInt32().Should().Be(1);
        root.GetProperty("notCommitted").GetInt32().Should().Be(1);
        var items = root.GetProperty("items").EnumerateArray().ToArray();
        items.Should().HaveCount(2);
        items[0].GetProperty("id").GetGuid().Should().Be(committedId);
        items[0].GetProperty("committed").GetBoolean().Should().BeTrue();
        var first = items[0].GetProperty("result");
        first.GetProperty("outcome").GetString().Should().Be("Committed");
        first.GetProperty("childId").GetGuid().Should().Be(childId);
        first.GetProperty("parentId").GetGuid().Should().Be(parentId);
        first.GetProperty("urls").EnumerateArray().Select(u => u.GetProperty("outcome").GetString())
            .Should().Equal("Attached", "Conflict");
        items[1].GetProperty("committed").GetBoolean().Should().BeFalse();
        items[1].GetProperty("result").GetProperty("outcome").GetString().Should().Be("Conflict");
        items.SelectMany(i => i.EnumerateObject().Select(p => p.Name)).Distinct()
            .Should().BeEquivalentTo(["id", "committed", "result"]);
    }

    [Fact(DisplayName =
        "Only committed items count as committed in the answer: a conflict, a refusal and a failure each raise notCommitted, never committed.")]
    public async Task only_committed_items_are_counted()
    {
        // Arrange
        var sut = Build(true, ["supervise"], "sup|1", [
            new StagedBulkApproveItem(Guid.NewGuid(), StagedCommitOutcome.Of(StagedCommitOutcomeKind.Committed)),
            new StagedBulkApproveItem(Guid.NewGuid(), StagedCommitOutcome.Of(StagedCommitOutcomeKind.NotPermitted)),
            new StagedBulkApproveItem(Guid.NewGuid(), StagedCommitOutcome.Of(StagedCommitOutcomeKind.NotFound)),
            new StagedBulkApproveItem(Guid.NewGuid(), StagedCommitOutcome.Of(StagedCommitOutcomeKind.Rejected))
        ]);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await sut.BulkApprove(req.Object, Body(4), req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.OK, "per-item failures are in the body, not the status");
        using var json = await ReadBody(result);
        json.RootElement.GetProperty("committed").GetInt32().Should().Be(1);
        json.RootElement.GetProperty("notCommitted").GetInt32().Should().Be(3);
    }

    [Fact(DisplayName =
        "Items the time budget left unstarted are counted as notAttempted and never as committed or notCommitted, so the supervisor knows to resend only those.")]
    public async Task not_attempted_items_are_counted_separately()
    {
        // Arrange
        var sut = Build(true, ["supervise"], "sup|1", [
            new StagedBulkApproveItem(Guid.NewGuid(), StagedCommitOutcome.Of(StagedCommitOutcomeKind.Committed)),
            new StagedBulkApproveItem(Guid.NewGuid(), StagedCommitOutcome.Of(StagedCommitOutcomeKind.Conflict)),
            new StagedBulkApproveItem(Guid.NewGuid(), StagedCommitOutcome.Of(StagedCommitOutcomeKind.NotAttempted)),
            new StagedBulkApproveItem(Guid.NewGuid(), StagedCommitOutcome.Of(StagedCommitOutcomeKind.NotAttempted))
        ]);

        // Act
        var result = await Call(sut, Body(4));

        // Assert
        using var json = await ReadBody(result);
        json.RootElement.GetProperty("committed").GetInt32().Should().Be(1);
        json.RootElement.GetProperty("notCommitted").GetInt32().Should().Be(1);
        json.RootElement.GetProperty("notAttempted").GetInt32().Should().Be(2);
    }
}
