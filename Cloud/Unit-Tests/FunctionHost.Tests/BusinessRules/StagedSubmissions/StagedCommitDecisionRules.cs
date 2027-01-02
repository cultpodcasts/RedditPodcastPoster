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
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Staging;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.StagedSubmissions;

/// <summary>
/// The commit body the website documents (<c>kind</c>, <c>parent</c> existing|new, none for a Film) carries no parent
/// kind, so the controller derives it from the committed kind (#1861). Command only: the response is an outcome.
/// </summary>
public class StagedCommitDecisionRules
{
    private const string Curator = "curator|1";
    private const string ETag = "\"etag-1\"";

    private readonly AutoMocker _mocker = new();

    public static TheoryData<string, StagedSubmissionParentKind> ParentKinds => new()
    {
        { "Episode", StagedSubmissionParentKind.Podcast },
        { "TvShowEpisode", StagedSubmissionParentKind.TvShow },
        { "NewsReport", StagedSubmissionParentKind.NewsOrganisation }
    };

    [Theory(DisplayName =
        "A commit with an existing parent sets the decision's parent kind from the committed kind: episode to podcast, TV episode to TV show, news report to news organisation, so the committer's kind check passes (#1861).")]
    [MemberData(nameof(ParentKinds))]
    public async Task existing_parent_kind_is_derived_from_the_kind(string kind, StagedSubmissionParentKind expected)
    {
        // Arrange
        var parentId = Guid.NewGuid();
        var captured = CaptureDecision();
        var sut = Build();
        var (req, _) = RequestWithIfMatch();

        // Act
        var result = await sut.Commit(req.Object, Guid.NewGuid(), new StagedSubmissionCommitRequest
        {
            Kind = kind,
            Parent = new StagedSubmissionCommitParent { Mode = "existing", Id = parentId }
        }, req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Accepted);
        captured.Decision.Should().NotBeNull();
        captured.Decision!.ParentKind.Should().Be(expected);
        captured.Decision.ParentId.Should().Be(parentId);
        captured.Decision.NewParentName.Should().BeNull();
    }

    [Theory(DisplayName =
        "A commit with a new parent draft sets the decision's parent kind from the committed kind and carries the trimmed draft name (#1861).")]
    [MemberData(nameof(ParentKinds))]
    public async Task new_parent_kind_is_derived_from_the_kind(string kind, StagedSubmissionParentKind expected)
    {
        // Arrange
        var captured = CaptureDecision();
        var sut = Build();
        var (req, _) = RequestWithIfMatch();

        // Act
        var result = await sut.Commit(req.Object, Guid.NewGuid(), new StagedSubmissionCommitRequest
        {
            Kind = kind,
            Parent = new StagedSubmissionCommitParent
            {
                Mode = "new",
                Draft = new StagedSubmissionCommitDraft { Name = "  A Name  " }
            }
        }, req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Accepted);
        captured.Decision!.ParentKind.Should().Be(expected);
        captured.Decision.NewParentName.Should().Be("A Name");
        captured.Decision.ParentId.Should().BeNull();
    }

    [Fact(DisplayName =
        "A Film commits with no parent: the decision has no parent kind, id or name, so the committer's 'A film has no parent' check passes (#1861).")]
    public async Task film_without_a_parent_commits_with_no_parent_kind()
    {
        // Arrange
        var captured = CaptureDecision();
        var sut = Build();
        var (req, _) = RequestWithIfMatch();

        // Act
        var result = await sut.Commit(req.Object, Guid.NewGuid(),
            new StagedSubmissionCommitRequest { Kind = "Film" }, req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Accepted);
        captured.Decision.Should().NotBeNull();
        captured.Decision!.Kind.Should().Be(ContentKind.Film);
        captured.Decision.ParentKind.Should().BeNull();
        captured.Decision.ParentId.Should().BeNull();
        captured.Decision.NewParentName.Should().BeNull();
    }

    [Theory(DisplayName =
        "A Film sent with a parent (existing or new) is refused with the InvalidDecision outcome and the message 'A film has no parent.', not an exception, and the committer is never called (#1861).")]
    [InlineData("existing")]
    [InlineData("new")]
    public async Task film_with_a_parent_is_refused_with_a_clear_outcome(string mode)
    {
        // Arrange
        var sut = Build();
        var (req, _) = RequestWithIfMatch();
        var parent = new StagedSubmissionCommitParent
        {
            Mode = mode,
            Id = mode == "existing" ? Guid.NewGuid() : null,
            Draft = mode == "new" ? new StagedSubmissionCommitDraft { Name = "Nope" } : null
        };

        // Act
        var result = await sut.Commit(req.Object, Guid.NewGuid(),
            new StagedSubmissionCommitRequest { Kind = "Film", Parent = parent },
            req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var body = await Body(result);
        body.RootElement.GetProperty("outcome").GetString().Should().Be("InvalidDecision");
        body.RootElement.GetProperty("message").GetString().Should().Be("A film has no parent.");
        _mocker.GetMock<IStagedSubmissionCommitter>().Verify(
            c => c.Commit(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<StagedSubmissionDecision?>(),
                It.IsAny<string>(), It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Theory(DisplayName =
        "A parent is still required for every kind except Film: an episode, TV episode or news report with no parent is refused with 400 before the committer runs (#1861).")]
    [InlineData("Episode")]
    [InlineData("TvShowEpisode")]
    [InlineData("NewsReport")]
    public async Task parent_is_required_for_every_kind_except_film(string kind)
    {
        // Arrange
        var sut = Build();
        var (req, _) = RequestWithIfMatch();

        // Act
        var result = await sut.Commit(req.Object, Guid.NewGuid(),
            new StagedSubmissionCommitRequest { Kind = kind }, req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _mocker.GetMock<IStagedSubmissionCommitter>().Verify(
            c => c.Commit(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<StagedSubmissionDecision?>(),
                It.IsAny<string>(), It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "A claimed-owner refusal answers 422 Rejected with the claimant's id and kind as optional fields, so the client can link to the owner; a refusal without a claimant omits them (#1861).")]
    public async Task claimed_owner_refusal_carries_the_claimant_id()
    {
        // Arrange
        var claimant = Guid.NewGuid();
        _mocker.GetMock<IStagedSubmissionCommitter>()
            .Setup(c => c.Commit(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<StagedSubmissionDecision?>(),
                It.IsAny<string>(), It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StagedCommitOutcome(StagedCommitOutcomeKind.Rejected,
                Message: "The new TvShow could not be created: PodcastOwnsOwner.",
                ClaimantId: claimant, ClaimantKind: StagedSubmissionClaimantKind.Podcast));
        var sut = Build();
        var (req, _) = RequestWithIfMatch();

        // Act
        var result = await sut.Commit(req.Object, Guid.NewGuid(), new StagedSubmissionCommitRequest
        {
            Kind = "TvShowEpisode",
            Parent = new StagedSubmissionCommitParent
            {
                Mode = "new", Draft = new StagedSubmissionCommitDraft { Name = "Show" }
            }
        }, req.Object.FunctionContext, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        using var body = await Body(result);
        body.RootElement.GetProperty("outcome").GetString().Should().Be("Rejected");
        body.RootElement.GetProperty("claimantId").GetGuid().Should().Be(claimant);
        body.RootElement.GetProperty("claimantKind").GetString().Should().Be("Podcast");
    }

    [Fact(DisplayName =
        "A command outcome without a claimant omits claimantId and claimantKind, so existing clients see the same body as before (#1861).")]
    public async Task outcome_without_a_claimant_omits_the_fields()
    {
        // Arrange
        CaptureDecision();
        var sut = Build();
        var (req, _) = RequestWithIfMatch();

        // Act
        var result = await sut.Commit(req.Object, Guid.NewGuid(),
            new StagedSubmissionCommitRequest { Kind = "Film" }, req.Object.FunctionContext, CancellationToken.None);

        // Assert
        using var body = await Body(result);
        body.RootElement.TryGetProperty("claimantId", out _).Should().BeFalse();
        body.RootElement.TryGetProperty("claimantKind", out _).Should().BeFalse();
    }

    private DecisionCapture CaptureDecision()
    {
        var capture = new DecisionCapture();
        _mocker.GetMock<IStagedSubmissionCommitter>()
            .Setup(c => c.Commit(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<StagedSubmissionDecision?>(),
                It.IsAny<string>(), It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, string?, StagedSubmissionDecision?, string, IndexingContext, CancellationToken>(
                (_, _, decision, _, _, _) => capture.Decision = decision)
            .ReturnsAsync(new StagedCommitOutcome(StagedCommitOutcomeKind.Committed, ContentKind.Film));
        return capture;
    }

    private StagedSubmissionsController Build()
    {
        _mocker.Use<Microsoft.Extensions.Logging.ILogger<StagedSubmissionsController>>(
            NullLogger<StagedSubmissionsController>.Instance);
        _mocker.Use(Options.Create(new HostingOptions { UserRoles = [] }));
        _mocker.Use(Options.Create(new SubmitStagingOptions { Enabled = false }));
        _mocker.Use(Options.Create(new IndexerOptions { ReleasedDaysAgo = 7 }));
        var claims = new List<ClientPrincipalClaim>
        {
            new() { Type = "permissions", Value = "curate" },
            new() { Type = ClaimTypes.NameIdentifier, Value = Curator }
        };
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

    private static (Mock<HttpRequestData> Req, Mock<HttpResponseData> Response) RequestWithIfMatch()
    {
        var (req, response) = HttpTestHelpers.CreateRequestResponse("POST");
        var headers = new HttpHeadersCollection();
        headers.Add("If-Match", ETag);
        req.Setup(r => r.Headers).Returns(headers);
        return (req, response);
    }

    private static async Task<JsonDocument> Body(HttpResponseData result)
    {
        result.Body.Position = 0;
        using var reader = new StreamReader(result.Body, leaveOpen: true);
        return JsonDocument.Parse(await reader.ReadToEndAsync());
    }

    private sealed class DecisionCapture
    {
        public StagedSubmissionDecision? Decision { get; set; }
    }
}
