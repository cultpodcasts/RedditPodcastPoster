using System.Net;
using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Azure.Functions.Worker.Http;
using Moq;
using Moq.AutoMock;
using Api.Handlers;
using Api.Handlers.SubmitUrl;
using Api.Models;
using Api.Services.SubmitUrl;
using RedditPodcastPoster.Auth0.Models;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.UrlSubmission.Staging;
using Xunit;
using FunctionHost.Tests.Api;

namespace FunctionHost.Tests.Api.Handlers;

/// <summary>The handler half of <c>X-Submit-Staging</c> (#1813): attribution and the staged response body.</summary>
public class PostSubmitUrlHandlerStagingTests
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private SubmitUrlRequest? _seen;
    private SubmitUrlResult _serviceResult = new(SubmitUrlStatus.Failed);

    public PostSubmitUrlHandlerStagingTests()
    {
        _mocker.GetMock<ISubmitUrlService>()
            .Setup(s => s.SubmitAsync(It.IsAny<SubmitUrlRequest>(), It.IsAny<CancellationToken>()))
            .Callback<SubmitUrlRequest, CancellationToken>((request, _) => _seen = request)
            .ReturnsAsync(() => _serviceResult);
    }

    private ClientPrincipal Principal(string? subject, params string[] permissions) => new()
    {
        Claims =
        [
            .. subject == null
                ? []
                : new[] { new ClientPrincipalClaim { Type = ClaimTypes.NameIdentifier, Value = subject } },
            .. permissions.Select(p => new ClientPrincipalClaim { Type = "permissions", Value = p })
        ]
    };

    private async Task<HttpResponseData> Handle(ClientPrincipal principal, bool stageRequested)
    {
        var handler = _mocker.CreateInstance<PostSubmitUrlHandler>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");
        return await handler.Handle(
            new HandlerContext(req.Object, principal),
            new SubmitUrlRequest { Url = new Uri("https://example.com/a"), StageRequested = stageRequested },
            CancellationToken.None);
    }

    private static async Task<JsonDocument> Body(HttpResponseData response)
    {
        response.Body.Position = 0;
        using var reader = new StreamReader(response.Body, leaveOpen: true);
        return JsonDocument.Parse(await reader.ReadToEndAsync());
    }

    [Theory(DisplayName =
        "A curate caller's staged submit is attributed Permission curate and a submit-only caller's Permission submit, with their own subject and not supervised (#1813).")]
    [InlineData("curate", "curate")]
    [InlineData("submit", "submit")]
    public async Task staged_submit_is_attributed_by_scope(string scope, string expectedPermission)
    {
        // Arrange
        var subject = _fixture.CreateTitle();

        // Act
        await Handle(Principal(subject, scope), stageRequested: true);

        // Assert
        _seen!.StagingSubmitter.Should().NotBeNull();
        _seen.StagingSubmitter!.Subject.Should().Be(subject);
        _seen.StagingSubmitter.Permission.Should().Be(expectedPermission);
        _seen.StagingSubmitter.Supervised.Should().BeFalse();
    }

    [Fact(DisplayName =
        "A caller holding both curate and submit is attributed curate.")]
    public async Task curate_wins_over_submit()
    {
        // Arrange
        var principal = Principal(_fixture.CreateTitle(), "submit", "curate");

        // Act
        await Handle(principal, stageRequested: true);

        // Assert
        _seen!.StagingSubmitter!.Permission.Should().Be("curate");
    }

    [Fact(DisplayName =
        "A token with no subject leaves the staging submitter unset, so the service refuses rather than submitting immediately.")]
    public async Task blank_subject_leaves_no_submitter()
    {
        // Arrange
        var principal = Principal(null, "curate");

        // Act
        await Handle(principal, stageRequested: true);

        // Assert
        _seen!.StagingSubmitter.Should().BeNull();
    }

    [Fact(DisplayName =
        "Without the header no staging submitter is attached, so the request is the one the service handled before staging existed.")]
    public async Task no_header_no_submitter()
    {
        // Act
        await Handle(Principal(_fixture.CreateTitle(), "curate"), stageRequested: false);

        // Assert
        _seen!.StageRequested.Should().BeFalse();
        _seen.StagingSubmitter.Should().BeNull();
    }

    [Fact(DisplayName =
        "A staged outcome is a 200 whose body is { staged: { id, kind, confidence } } only: no resource, no success or error keys (CQRS), with the same strings as the staged document.")]
    public async Task staged_response_is_the_acknowledgement_only()
    {
        // Arrange
        var id = _fixture.CreateGuid();
        _serviceResult = new SubmitUrlResult(
            SubmitUrlStatus.Staged,
            Staged: StageOutcome.Staged(id, new StagedSubmissionGuess
            {
                Kind = ContentKind.TvShowEpisode,
                Confidence = StagedSubmissionConfidence.High,
                Reasons = [_fixture.CreateTitle()],
                Alternatives = [ContentKind.Film]
            }));

        // Act
        var response = await Handle(Principal(_fixture.CreateTitle(), "submit"), stageRequested: true);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var doc = await Body(response);
        doc.RootElement.EnumerateObject().Select(x => x.Name).Should().Equal("staged");
        var staged = doc.RootElement.GetProperty("staged");
        staged.EnumerateObject().Select(x => x.Name).Should().Equal("id", "kind", "confidence");
        staged.GetProperty("id").GetGuid().Should().Be(id);
        staged.GetProperty("kind").GetString().Should().Be("TvShowEpisode");
        staged.GetProperty("confidence").GetString().Should().Be("High");
    }

    [Fact(DisplayName =
        "An already-awaiting-review result is a 409 with a message and no staged id.")]
    public async Task already_awaiting_review_is_a_conflict_without_an_id()
    {
        // Arrange
        _serviceResult = new SubmitUrlResult(SubmitUrlStatus.AlreadyAwaitingReview, Message: _fixture.CreateTitle());

        // Act
        var response = await Handle(Principal(_fixture.CreateTitle(), "submit"), stageRequested: true);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        using var doc = await Body(response);
        doc.RootElement.EnumerateObject().Select(x => x.Name).Should().Equal("message");
    }
}
