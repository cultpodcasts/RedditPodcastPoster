using System.Security.Claims;
using Api.Configuration;
using Api.Controllers;
using Api.Dtos;
using Api.Factories;
using Api.Services.Discovery;
using AutoFixture;
using Azure.Diagnostics;
using FluentAssertions;
using FunctionHost.Tests.Api;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Auth0.Models;
using RedditPodcastPoster.Configuration.Options;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Staging;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.StagedSubmissions;

/// <summary>Which supervisors a staged item records, and who is treated as an admin when deciding it (#2250).</summary>
public class StagedSubmissionRecordedSupervisorRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    private StagedSubmissionsController Build(params (string Type, string Value)[] claims)
    {
        _mocker.Use(Options.Create(new HostingOptions { UserRoles = [] }));
        _mocker.Use(Options.Create(new SubmitStagingOptions { Enabled = true }));
        _mocker.Use(Options.Create(new IndexerOptions { ReleasedDaysAgo = 7 }));
        _mocker.GetMock<IClientPrincipalFactory>()
            .Setup(x => x.CreateAsync(It.IsAny<HttpRequestData>()))
            .ReturnsAsync(new ClientPrincipal
            {
                Claims = claims.Select(x => new ClientPrincipalClaim { Type = x.Type, Value = x.Value })
                    .Append(new ClientPrincipalClaim
                        { Type = ClaimTypes.NameIdentifier, Value = _fixture.Create<string>() })
                    .ToList()
            });
        _mocker.GetMock<IMemoryProbeOrchestrator>()
            .Setup(x => x.Start(It.IsAny<string>()))
            .Returns(_mocker.GetMock<IMemoryProbeScope>().Object);
        var committer = _mocker.GetMock<IStagedSubmissionCommitter>();
        committer.Setup(x => x.SubmitForSupervisorReview(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<string>(),
                It.IsAny<StagedSubmissionDecision>(), It.IsAny<IReadOnlyList<string>?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(StagedCommitOutcome.Of(StagedCommitOutcomeKind.AwaitingSupervisorReview));
        committer.Setup(x => x.ApproveSupervisorReview(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<string>(),
                It.IsAny<bool>(), It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(StagedCommitOutcome.Of(StagedCommitOutcomeKind.Committed));
        committer.Setup(x => x.ReturnSupervisorReview(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<string>(),
                It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(StagedCommitOutcome.Of(StagedCommitOutcomeKind.Returned));
        _mocker.GetMock<global::Api.Services.Discovery.IStagedDiscoveryCardReader>()
            .Setup(x => x.Read(It.IsAny<IReadOnlyCollection<RedditPodcastPoster.Models.StagedSubmissions.StagedSubmission>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, global::Api.Dtos.StagedSubmissionDiscoveryDto>());
        return _mocker.CreateInstance<StagedSubmissionsController>();
    }

    private static HttpRequestData Request()
    {
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");
        var headers = new HttpHeadersCollection();
        headers.Add("If-Match", "\"etag\"");
        req.Setup(x => x.Headers).Returns(headers);
        return req.Object;
    }

    [Theory(DisplayName =
        "A supervised curator's Add records the supervisors named on their sign-in, as a held Discovery submission does.")]
    [InlineData(0)]
    [InlineData(2)]
    public async Task add_records_the_supervisors_on_the_sign_in(int count)
    {
        // Arrange
        var supervisors = _fixture.CreateMany<string>(count).ToArray();
        var sut = Build(supervisors
            .Select(x => (DiscoveryPermissions.SupervisorsClaim, x))
            .Append(("permissions", "curate:supervised"))
            .ToArray());
        var req = Request();
        var body = new StagedSubmissionCommitRequest
        {
            Kind = "Episode",
            Parent = new StagedSubmissionCommitParent
            {
                Mode = "new",
                Draft = new StagedSubmissionCommitDraft { Name = _fixture.Create<string>() }
            }
        };

        // Act
        await sut.Commit(req, Guid.NewGuid(), body, req.FunctionContext, CancellationToken.None);

        // Assert
        _mocker.GetMock<IStagedSubmissionCommitter>().Verify(x => x.SubmitForSupervisorReview(
            It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<StagedSubmissionDecision>(),
            It.Is<IReadOnlyList<string>?>(y => y!.SequenceEqual(supervisors)), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Theory(DisplayName = "Approve and return treat only an admin as able to act whoever the recorded supervisors are.")]
    [InlineData("admin", true)]
    [InlineData("supervise", false)]
    public async Task approve_and_return_say_whether_the_caller_is_an_admin(string permission, bool isAdmin)
    {
        // Arrange
        var sut = Build(("permissions", permission));
        var approval = Request();
        var sendBack = Request();

        // Act
        await sut.Approve(approval, Guid.NewGuid(), approval.FunctionContext, CancellationToken.None);
        await sut.Return(sendBack, Guid.NewGuid(), new StagedSubmissionDiscardRequest { Reason = _fixture.Create<string>() },
            sendBack.FunctionContext, CancellationToken.None);

        // Assert
        var committer = _mocker.GetMock<IStagedSubmissionCommitter>();
        committer.Verify(x => x.ApproveSupervisorReview(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<string>(),
            isAdmin, It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()), Times.Once);
        committer.Verify(x => x.ReturnSupervisorReview(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<string>(),
            isAdmin, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }
}
