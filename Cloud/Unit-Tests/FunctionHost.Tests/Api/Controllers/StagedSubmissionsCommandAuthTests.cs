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
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Staging;
using Xunit;
using FunctionHost.Tests.Api;

namespace FunctionHost.Tests.Api.Controllers;

public class StagedSubmissionsCommandAuthTests
{
    private const string Curator = "curator|1";
    private const string Submitter = "submitter|2";
    private const string OtherSubmitter = "submitter|3";
    private const string ETag = "\"etag-1\"";

    private readonly AutoMocker _mocker = new();

    [Fact(DisplayName =
        "With submitStaging off a curator can still commit a pending staged item: the route answers 202 and the committer runs, so staged documents are never stranded by the flag (#1844).")]
    public async Task flag_off_commit_still_commits_a_pending_item()
    {
        // Arrange
        var id = Guid.NewGuid();
        _mocker.GetMock<IStagedSubmissionCommitter>()
            .Setup(c => c.Commit(id, ETag, It.IsAny<StagedSubmissionDecision?>(), Curator,
                It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StagedCommitOutcome(StagedCommitOutcomeKind.Committed, ContentKind.Episode));
        var sut = Build(enabled: false, scopes: ["curate"], subject: Curator, principalPresent: true);
        var (req, _) = RequestWithIfMatch();

        // Act
        var result = await sut.Commit(req.Object, id, ValidBody(), req.Object.FunctionContext,
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Accepted);
        _mocker.GetMock<IStagedSubmissionCommitter>().Verify(
            c => c.Commit(id, ETag, It.IsAny<StagedSubmissionDecision?>(), Curator,
                It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "With submitStaging off a supervised curator's commit is rejected with 404 and the Disabled outcome and a message, the same status as flag-off approve and return, so no unreachable review item is created (#1849).")]
    public async Task flag_off_supervised_commit_is_rejected_as_disabled()
    {
        // Arrange
        var id = Guid.NewGuid();
        _mocker.GetMock<IStagedSubmissionCommitter>()
            .Setup(c => c.SubmitForSupervisorReview(id, ETag, Curator, It.IsAny<StagedSubmissionDecision>(),
                It.IsAny<IReadOnlyList<string>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(StagedCommitOutcome.Of(StagedCommitOutcomeKind.Disabled, "Supervised submissions are unavailable."));
        var sut = Build(enabled: false, scopes: ["curate:supervised"], subject: Curator, principalPresent: true);
        var (req, _) = RequestWithIfMatch();

        // Act
        var result = await sut.Commit(req.Object, id, ValidBody(), req.Object.FunctionContext,
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.NotFound);
        _mocker.GetMock<IStagedSubmissionCommitter>().Verify(
            c => c.SubmitForSupervisorReview(id, ETag, Curator, It.IsAny<StagedSubmissionDecision>(),
                It.IsAny<IReadOnlyList<string>?>(), It.IsAny<CancellationToken>()),
            Times.Once);
        _mocker.GetMock<IStagedSubmissionCommitter>().Verify(
            c => c.Commit(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<StagedSubmissionDecision?>(),
                It.IsAny<string>(), It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Theory(DisplayName =
        "The commit and discard routes keep their scopes whatever the flag: a supervise-only caller can neither commit nor discard (#1844).")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task commit_and_discard_scopes_are_unchanged_by_the_flag(bool enabled)
    {
        // Arrange
        var sut = Build(enabled: enabled, scopes: ["supervise"], subject: Curator, principalPresent: true);
        var (commitReq, _) = RequestWithIfMatch();
        var (discardReq, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var commit = await sut.Commit(commitReq.Object, Guid.NewGuid(), ValidBody(),
            commitReq.Object.FunctionContext, CancellationToken.None);
        var discard = await sut.Discard(discardReq.WithJsonBody(Reason("not allowed")), Guid.NewGuid(),
            discardReq.Object.FunctionContext, CancellationToken.None);

        // Assert
        commit.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        discard.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        VerifyNoCommit();
        VerifyNoDiscard();
    }

    [Fact(DisplayName =
        "A request with no principal is 401 on commit when the flag is on, so anonymous callers never commit.")]
    public async Task missing_principal_commit_returns_unauthorised()
    {
        // Arrange
        var sut = Build(enabled: true, scopes: [], subject: null, principalPresent: false);
        var (req, _) = RequestWithIfMatch();

        // Act
        var result = await sut.Commit(req.Object, Guid.NewGuid(), ValidBody(), req.Object.FunctionContext,
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        VerifyNoCommit();
    }

    [Fact(DisplayName =
        "A submitter (submit only) cannot commit a staged item, because commit is a curator action (proposal §4.2).")]
    public async Task submitter_commit_returns_unauthorised()
    {
        // Arrange
        var sut = Build(enabled: true, scopes: ["submit"], subject: Submitter, principalPresent: true);
        var (req, _) = RequestWithIfMatch();

        // Act
        var result = await sut.Commit(req.Object, Guid.NewGuid(), ValidBody(), req.Object.FunctionContext,
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        VerifyNoCommit();
    }

    [Fact(DisplayName =
        "A commit without If-Match answers 428 and commits nothing, because the curator must name the ETag they saw.")]
    public async Task commit_without_if_match_returns_precondition_required()
    {
        // Arrange
        var sut = Build(enabled: true, scopes: ["curate"], subject: Curator, principalPresent: true);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await sut.Commit(req.Object, Guid.NewGuid(), ValidBody(), req.Object.FunctionContext,
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be((HttpStatusCode)428);
        VerifyNoCommit();
    }

    [Fact(DisplayName =
        "A commit with no body answers 400 and commits nothing.")]
    public async Task commit_without_body_returns_bad_request()
    {
        // Arrange
        var sut = Build(enabled: true, scopes: ["curate"], subject: Curator, principalPresent: true);
        var (req, _) = RequestWithIfMatch();

        // Act
        var result = await sut.Commit(req.Object, Guid.NewGuid(), null, req.Object.FunctionContext,
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        VerifyNoCommit();
    }

    [Fact(DisplayName =
        "A commit with an unknown content kind answers 400, so a typo never commits the wrong kind.")]
    public async Task commit_unknown_kind_returns_bad_request()
    {
        // Arrange
        var sut = Build(enabled: true, scopes: ["curate"], subject: Curator, principalPresent: true);
        var (req, _) = RequestWithIfMatch();
        var body = ValidBody();
        body.Kind = "Movie";

        // Act
        var result = await sut.Commit(req.Object, Guid.NewGuid(), body, req.Object.FunctionContext,
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        VerifyNoCommit();
    }

    [Fact(DisplayName =
        "A commit whose parent is neither an existing id nor a new named draft answers 400.")]
    public async Task commit_invalid_parent_returns_bad_request()
    {
        // Arrange
        var sut = Build(enabled: true, scopes: ["curate"], subject: Curator, principalPresent: true);
        var (req, _) = RequestWithIfMatch();
        var body = ValidBody();
        body.Parent = new StagedSubmissionCommitParent { Mode = "existing", Id = null };

        // Act
        var result = await sut.Commit(req.Object, Guid.NewGuid(), body, req.Object.FunctionContext,
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        VerifyNoCommit();
    }

    [Fact(DisplayName =
        "A curator's commit runs the commit as that curator with the If-Match ETag and answers 202 with the outcome.")]
    public async Task curator_commit_runs_commit_and_accepts()
    {
        // Arrange
        var id = Guid.NewGuid();
        _mocker.GetMock<IStagedSubmissionCommitter>()
            .Setup(c => c.Commit(id, ETag, It.IsAny<StagedSubmissionDecision?>(), Curator,
                It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StagedCommitOutcome(StagedCommitOutcomeKind.Committed, ContentKind.Episode));
        var sut = Build(enabled: true, scopes: ["curate"], subject: Curator, principalPresent: true);
        var (req, _) = RequestWithIfMatch();

        // Act
        var result = await sut.Commit(req.Object, id, ValidBody(), req.Object.FunctionContext,
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Accepted);
        _mocker.GetMock<IStagedSubmissionCommitter>().Verify(
            c => c.Commit(id, ETag,
                It.Is<StagedSubmissionDecision?>(d => d != null && d.Kind == ContentKind.Episode
                    && d.NewParentName == "A New Podcast"),
                Curator, It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "A supervised curator (curate:supervised only) does not commit: the item goes to supervisor review, so a supervisor decides.")]
    public async Task supervised_curator_commit_goes_to_supervisor_review()
    {
        // Arrange
        var id = Guid.NewGuid();
        _mocker.GetMock<IStagedSubmissionCommitter>()
            .Setup(c => c.SubmitForSupervisorReview(id, ETag, Curator, It.IsAny<StagedSubmissionDecision>(),
                It.IsAny<IReadOnlyList<string>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(StagedCommitOutcome.Of(StagedCommitOutcomeKind.AwaitingSupervisorReview));
        var sut = Build(enabled: true, scopes: ["curate:supervised"], subject: Curator, principalPresent: true);
        var (req, _) = RequestWithIfMatch();

        // Act
        var result = await sut.Commit(req.Object, id, ValidBody(), req.Object.FunctionContext,
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Accepted);
        _mocker.GetMock<IStagedSubmissionCommitter>().Verify(
            c => c.Commit(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<StagedSubmissionDecision?>(),
                It.IsAny<string>(), It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "A supervised curator's Add never commits, even though they also hold curate: the item goes to supervisor review (#2021).")]
    public async Task supervised_curator_with_curate_never_commits()
    {
        // Arrange
        var id = Guid.NewGuid();
        _mocker.GetMock<IStagedSubmissionCommitter>()
            .Setup(c => c.SubmitForSupervisorReview(id, ETag, Curator, It.IsAny<StagedSubmissionDecision>(),
                It.IsAny<IReadOnlyList<string>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(StagedCommitOutcome.Of(StagedCommitOutcomeKind.AwaitingSupervisorReview));
        var sut = Build(enabled: true, scopes: ["curate", "curate:supervised"], subject: Curator, principalPresent: true);
        var (req, _) = RequestWithIfMatch();

        // Act
        var result = await sut.Commit(req.Object, id, ValidBody(), req.Object.FunctionContext,
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Accepted);
        _mocker.GetMock<IStagedSubmissionCommitter>().Verify(
            c => c.Commit(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<StagedSubmissionDecision?>(),
                It.IsAny<string>(), It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact(DisplayName = "A supervised curator cannot use Add all high-confidence: 403 and nothing is committed (#2021).")]
    public async Task supervised_curator_cannot_commit_high_confidence()
    {
        // Arrange
        var sut = Build(enabled: true, scopes: ["curate", "curate:supervised"], subject: Curator, principalPresent: true);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await sut.CommitHighConfidence(req.Object, req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _mocker.GetMock<IStagedSubmissionBulkCommitter>().VerifyNoOtherCalls();
    }

    [Theory(DisplayName =
        "A commit outcome maps to its HTTP status: not found 404, stale ETag 412, lease held 409, not permitted 403.")]
    [InlineData(StagedCommitOutcomeKind.NotFound, HttpStatusCode.NotFound)]
    [InlineData(StagedCommitOutcomeKind.Conflict, HttpStatusCode.PreconditionFailed)]
    [InlineData(StagedCommitOutcomeKind.InProgress, HttpStatusCode.Conflict)]
    [InlineData(StagedCommitOutcomeKind.NotPermitted, HttpStatusCode.Forbidden)]
    public async Task commit_outcome_maps_to_status(StagedCommitOutcomeKind kind, HttpStatusCode expected)
    {
        // Arrange
        _mocker.GetMock<IStagedSubmissionCommitter>()
            .Setup(c => c.Commit(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<StagedSubmissionDecision?>(),
                It.IsAny<string>(), It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(StagedCommitOutcome.Of(kind));
        var sut = Build(enabled: true, scopes: ["curate"], subject: Curator, principalPresent: true);
        var (req, _) = RequestWithIfMatch();

        // Act
        var result = await sut.Commit(req.Object, Guid.NewGuid(), ValidBody(), req.Object.FunctionContext,
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(expected);
    }

    [Fact(DisplayName =
        "With submitStaging off a curator can still discard a pending staged item: the route answers an empty 202 and the service discards it (#1844).")]
    public async Task flag_off_discard_still_discards_a_pending_item()
    {
        // Arrange
        var id = Guid.NewGuid();
        SetupDiscard(DiscardOutcome.Discarded);
        var sut = Build(enabled: false, scopes: ["curate"], subject: Curator, principalPresent: true);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await sut.Discard(req.WithJsonBody(Reason("no longer relevant")), id,
            req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Accepted);
        _mocker.GetMock<IStagedSubmissionService>().Verify(
            s => s.Discard(id, "no longer relevant", new StagedSubmissionActor(Curator, true), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory(DisplayName =
        "A discard body with no reason or an empty one gets an empty 202 and is passed on to the service (#2332).")]
    [InlineData(null)]
    [InlineData("")]
    public async Task discard_without_a_reason_is_accepted(string? reason)
    {
        // Arrange
        var id = Guid.NewGuid();
        SetupDiscard(DiscardOutcome.Discarded);
        var sut = Build(enabled: true, scopes: ["curate"], subject: Curator, principalPresent: true);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await sut.Discard(req.WithJsonBody(Reason(reason)), id, req.Object.FunctionContext,
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Accepted);
        _mocker.GetMock<IStagedSubmissionService>().Verify(
            s => s.Discard(id, reason, new StagedSubmissionActor(Curator, true), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory(DisplayName =
        "A discard needs no body: an empty body, {}, null or a null reason, with no Content-Type, gets a 202 with no reason (#2332).")]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("{\"reason\":null}")]
    public async Task discard_with_no_body_is_accepted(string body)
    {
        // Arrange
        var id = Guid.NewGuid();
        SetupDiscard(DiscardOutcome.Discarded);
        var sut = Build(enabled: true, scopes: ["curate"], subject: Curator, principalPresent: true);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");
        req.Setup(r => r.Body).Returns(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(body)));

        // Act
        var result = await sut.Discard(req.Object, id, req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Accepted);
        _mocker.GetMock<IStagedSubmissionService>().Verify(
            s => s.Discard(id, null, new StagedSubmissionActor(Curator, true), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory(DisplayName =
        "A discard body that is not a JSON object with a text reason is a 400 and discards nothing (#2332).")]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("{\"reason\":1}")]
    public async Task discard_with_a_malformed_body_is_rejected(string body)
    {
        // Arrange
        var sut = Build(enabled: true, scopes: ["curate"], subject: Curator, principalPresent: true);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");
        req.Setup(r => r.Body).Returns(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(body)));

        // Act
        var result = await sut.Discard(req.Object, Guid.NewGuid(), req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        VerifyNoDiscard();
    }

    [Fact(DisplayName =
        "A submitter discards their own staged item with a reason and gets an empty 202, so they can withdraw it.")]
    public async Task submitter_discards_their_own_item()
    {
        // Arrange
        var item = StagedFor(Submitter);
        SetupGet(item);
        SetupDiscard(DiscardOutcome.Discarded);
        var sut = Build(enabled: true, scopes: ["submit"], subject: Submitter, principalPresent: true);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await sut.Discard(req.WithJsonBody(Reason("submitted by mistake")), item.Id,
            req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Accepted);
        _mocker.GetMock<IStagedSubmissionService>().Verify(
            s => s.Discard(item.Id, "submitted by mistake", new StagedSubmissionActor(Submitter, false), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A submitter's discard is passed to the service as a non-curator actor, and the service's NotFound for another subject's item is a 404, so existence is not revealed.")]
    public async Task submitter_cannot_discard_another_subjects_item()
    {
        // Arrange
        var item = StagedFor(OtherSubmitter);
        SetupDiscard(DiscardOutcome.NotFound);
        var sut = Build(enabled: true, scopes: ["submit"], subject: Submitter, principalPresent: true);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await sut.Discard(req.WithJsonBody(Reason("not mine")), item.Id, req.Object.FunctionContext,
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.NotFound);
        _mocker.GetMock<IStagedSubmissionService>().Verify(
            s => s.Discard(item.Id, "not mine", new StagedSubmissionActor(Submitter, false), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A curator's discard is passed to the service as a curator actor without a prior read, so the curator queue can clear any item.")]
    public async Task curator_discards_any_item()
    {
        // Arrange
        var id = Guid.NewGuid();
        SetupDiscard(DiscardOutcome.Discarded);
        var sut = Build(enabled: true, scopes: ["curate"], subject: Curator, principalPresent: true);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await sut.Discard(req.WithJsonBody(Reason("duplicate of a catalogue item")), id,
            req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Accepted);
        _mocker.GetMock<IStagedSubmissionService>().Verify(
            s => s.Discard(id, "duplicate of a catalogue item", new StagedSubmissionActor(Curator, true), It.IsAny<CancellationToken>()), Times.Once);
        _mocker.GetMock<IStagedSubmissionService>().Verify(
            s => s.Get(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory(DisplayName =
        "A discard outcome maps to its HTTP status: already finished 409, changed 412, not found 404.")]
    [InlineData(DiscardOutcome.AlreadyFinished, HttpStatusCode.Conflict)]
    [InlineData(DiscardOutcome.Conflict, HttpStatusCode.PreconditionFailed)]
    [InlineData(DiscardOutcome.NotFound, HttpStatusCode.NotFound)]
    public async Task discard_outcome_maps_to_status(DiscardOutcome outcome, HttpStatusCode expected)
    {
        // Arrange
        SetupDiscard(outcome);
        var sut = Build(enabled: true, scopes: ["curate"], subject: Curator, principalPresent: true);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await sut.Discard(req.WithJsonBody(Reason(" ")), Guid.NewGuid(), req.Object.FunctionContext,
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(expected);
    }

    [Fact(DisplayName =
        "A discard from a caller with no subject is a 404 and discards nothing, because there is no owner to match and no actor to record.")]
    public async Task discard_with_no_subject_is_not_found()
    {
        // Arrange
        var sut = Build(enabled: true, scopes: ["curate"], subject: null, principalPresent: true);
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");

        // Act
        var result = await sut.Discard(req.WithJsonBody(Reason("no subject")), Guid.NewGuid(),
            req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.NotFound);
        VerifyNoDiscard();
    }

    private StagedSubmissionsController Build(bool enabled, string[] scopes, string? subject, bool principalPresent)
    {
        _mocker.Use<Microsoft.Extensions.Logging.ILogger<StagedSubmissionsController>>(
            NullLogger<StagedSubmissionsController>.Instance);
        _mocker.Use(Options.Create(new HostingOptions { UserRoles = [] }));
        _mocker.Use(Options.Create(new SubmitStagingOptions { Enabled = enabled }));
        _mocker.Use(Options.Create(new IndexerOptions { ReleasedDaysAgo = 7 }));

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

    private static (Mock<HttpRequestData> Req, Mock<HttpResponseData> Response) RequestWithIfMatch()
    {
        var (req, response) = HttpTestHelpers.CreateRequestResponse("POST");
        var headers = new HttpHeadersCollection();
        headers.Add("If-Match", ETag);
        req.Setup(r => r.Headers).Returns(headers);
        return (req, response);
    }

    private static StagedSubmissionCommitRequest ValidBody() => new()
    {
        Kind = "Episode",
        Parent = new StagedSubmissionCommitParent
        {
            Mode = "new",
            Draft = new StagedSubmissionCommitDraft { Name = "A New Podcast" }
        }
    };

    private static StagedSubmissionDiscardRequest Reason(string? reason) => new() { Reason = reason };

    private void VerifyNoCommit()
    {
        _mocker.GetMock<IStagedSubmissionCommitter>().Verify(
            c => c.Commit(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<StagedSubmissionDecision?>(),
                It.IsAny<string>(), It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _mocker.GetMock<IStagedSubmissionCommitter>().Verify(
            c => c.SubmitForSupervisorReview(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<string>(),
                It.IsAny<StagedSubmissionDecision>(), It.IsAny<IReadOnlyList<string>?>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    private void VerifyNoDiscard() =>
        _mocker.GetMock<IStagedSubmissionService>().Verify(
            s => s.Discard(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<StagedSubmissionActor>(), It.IsAny<CancellationToken>()), Times.Never);

    private void SetupGet(StagedSubmission? item) =>
        _mocker.GetMock<IStagedSubmissionService>()
            .Setup(s => s.Get(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(item);

    private void SetupDiscard(DiscardOutcome outcome) =>
        _mocker.GetMock<IStagedSubmissionService>()
            .Setup(s => s.Discard(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<StagedSubmissionActor>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(outcome);

    private static StagedSubmission StagedFor(string subject) => new()
    {
        Id = Guid.NewGuid(),
        SubmittedUrl = new Uri("https://open.spotify.com/show/abc"),
        Submitter = new StagedSubmissionSubmitter { Subject = subject, Permission = "submit" }
    };
}
