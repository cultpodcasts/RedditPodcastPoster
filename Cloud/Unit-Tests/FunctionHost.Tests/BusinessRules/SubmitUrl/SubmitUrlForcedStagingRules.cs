using System.Security.Claims;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using Api.Handlers;
using Api.Handlers.SubmitUrl;
using Api.Models;
using Api.Services.SubmitUrl;
using RedditPodcastPoster.Auth0.Models;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.UrlSubmission.Staging;
using Xunit;
using FunctionHost.Tests.Api;

namespace FunctionHost.Tests.BusinessRules.SubmitUrl;

/// <summary>
/// #1864: with <c>submitStaging:Enabled</c> the server forces staging for a <c>POST api/SubmitUrl</c> caller who lacks the
/// <c>curate</c> scope; the <c>X-Submit-Staging</c> header is only a curator's opt-in and is never trusted for anyone else.
/// </summary>
public class SubmitUrlForcedStagingRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private SubmitUrlRequest? _seen;

    public SubmitUrlForcedStagingRules()
    {
        _mocker.GetMock<ISubmitUrlService>()
            .Setup(s => s.SubmitAsync(It.IsAny<SubmitUrlRequest>(), It.IsAny<CancellationToken>()))
            .Callback<SubmitUrlRequest, CancellationToken>((request, _) => _seen = request)
            .ReturnsAsync(new SubmitUrlResult(SubmitUrlStatus.Failed));
    }

    private static ClientPrincipal Principal(string? subject, params string[] permissions) => new()
    {
        Claims =
        [
            .. subject == null
                ? []
                : new[] { new ClientPrincipalClaim { Type = ClaimTypes.NameIdentifier, Value = subject } },
            .. permissions.Select(p => new ClientPrincipalClaim { Type = "permissions", Value = p })
        ]
    };

    private async Task Handle(ClientPrincipal principal, bool header, bool flagOn)
    {
        _mocker.Use<IOptions<SubmitStagingOptions>>(Options.Create(new SubmitStagingOptions { Enabled = flagOn }));
        var handler = _mocker.CreateInstance<PostSubmitUrlHandler>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");
        await handler.Handle(
            new HandlerContext(req.Object, principal),
            new SubmitUrlRequest { Url = new Uri("https://example.com/a"), StageRequested = header },
            CancellationToken.None);
    }

    [Theory(DisplayName =
        "Flag on: a caller without curate is staged whether the X-Submit-Staging header is absent or set, attributed Permission submit (#1864).")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task non_curate_is_always_staged(bool header)
    {
        // Arrange
        var subject = _fixture.CreateTitle();

        // Act
        await Handle(Principal(subject, "submit"), header, flagOn: true);

        // Assert
        _seen!.StageRequested.Should().BeTrue();
        _seen.StagingSubmitter!.Subject.Should().Be(subject);
        _seen.StagingSubmitter.Permission.Should().Be("submit");
    }

    [Fact(DisplayName =
        "Flag on: a supervised curator (curate:supervised, not curate) is staged too, because only the curate scope may skip staging (#1864).")]
    public async Task only_curate_may_skip_staging()
    {
        // Arrange
        var subject = _fixture.CreateTitle();

        // Act
        await Handle(Principal(subject, "curate:supervised"), header: false, flagOn: true);

        // Assert
        _seen!.StageRequested.Should().BeTrue();
        _seen.StagingSubmitter.Should().NotBeNull();
    }

    [Theory(DisplayName =
        "Flag on: a supervised curator who also holds curate is always staged, recorded as supervised, whatever the header says (#2021).")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task supervised_curator_with_curate_is_always_staged(bool header)
    {
        // Arrange
        var subject = _fixture.CreateTitle();

        // Act
        await Handle(Principal(subject, "curate", "curate:supervised"), header, flagOn: true);

        // Assert
        _seen!.StageRequested.Should().BeTrue();
        _seen.CanResolveServiceLinkConflict.Should().BeFalse();
        _seen.StagingSubmitter!.Permission.Should().Be("curate:supervised");
        _seen.StagingSubmitter.Supervised.Should().BeTrue();
    }

    [Theory(DisplayName = "Flag off: a supervised curator's submit is refused and nothing is submitted (#2021).")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task supervised_curator_is_refused_with_staging_off(bool header)
    {
        // Arrange
        var subject = _fixture.CreateTitle();

        // Act
        await Handle(Principal(subject, "curate", "curate:supervised"), header, flagOn: false);

        // Assert
        _mocker.GetMock<ISubmitUrlService>().Verify(
            s => s.SubmitAsync(It.IsAny<SubmitUrlRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "Flag on: a curate caller without the header keeps the existing immediate submit (no staging requested, no submitter) (#1864).")]
    public async Task curate_without_header_is_unchanged()
    {
        // Arrange
        var subject = _fixture.CreateTitle();

        // Act
        await Handle(Principal(subject, "curate"), header: false, flagOn: true);

        // Assert
        _seen!.StageRequested.Should().BeFalse();
        _seen.StagingSubmitter.Should().BeNull();
    }

    [Fact(DisplayName =
        "Flag on: a curate caller with the header is staged, attributed Permission curate (#1864).")]
    public async Task curate_with_header_is_staged()
    {
        // Arrange
        var subject = _fixture.CreateTitle();

        // Act
        await Handle(Principal(subject, "curate"), header: true, flagOn: true);

        // Assert
        _seen!.StageRequested.Should().BeTrue();
        _seen.StagingSubmitter!.Permission.Should().Be("curate");
    }

    [Fact(DisplayName =
        "Flag on: a non-curate token with no subject is still marked for staging with no submitter, so the service refuses instead of submitting immediately (#1864).")]
    public async Task non_curate_without_subject_fails_closed()
    {
        // Arrange
        var principal = Principal(null, "submit");

        // Act
        await Handle(principal, header: false, flagOn: true);

        // Assert
        _seen!.StageRequested.Should().BeTrue();
        _seen.StagingSubmitter.Should().BeNull();
    }

    [Theory(DisplayName =
        "Flag off: nothing is forced for anyone, so the request carries exactly what the header said and the submit is as before (#1864).")]
    [InlineData("submit", false)]
    [InlineData("submit", true)]
    [InlineData("curate", false)]
    [InlineData("curate", true)]
    public async Task flag_off_changes_nothing(string scope, bool header)
    {
        // Arrange
        var subject = _fixture.CreateTitle();

        // Act
        await Handle(Principal(subject, scope), header, flagOn: false);

        // Assert
        _seen!.StageRequested.Should().Be(header);
    }
}
