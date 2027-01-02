using System.Security.Claims;
using System.Text.Json;
using Api.Dtos;
using FunctionHost.Tests.Api;
using Api.Dtos.Extensions;
using Api.Handlers;
using Api.Handlers.Discovery;
using Api.Handlers.SubmitUrl;
using Api.Models;
using Api.Services.Discovery;
using Api.Services.SubmitUrl;
using AutoFixture;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Auth0.Models;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.UrlSubmission.Staging;
using Xunit;
using DiscoverySubmitRequest = Api.Models.DiscoverySubmitRequest;

namespace FunctionHost.Tests.BusinessRules;

/// <summary>#2214: a curator is shown by the display name Jon set for them, never by account details.</summary>
public class CuratorDisplayNameRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    private IHandlerContext Context(string? displayName, params string[] permissions)
    {
        var claims = permissions.Select(x => new ClientPrincipalClaim { Type = "permissions", Value = x })
            .Append(new ClientPrincipalClaim { Type = ClaimTypes.NameIdentifier, Value = _fixture.Create<string>() })
            .Append(new ClientPrincipalClaim { Type = "name", Value = _fixture.Create<string>() })
            .Append(new ClientPrincipalClaim { Type = "email", Value = _fixture.Create<string>() });
        if (displayName != null)
        {
            claims = claims.Append(new ClientPrincipalClaim
                { Type = DiscoveryPermissions.DisplayNameClaim, Value = displayName });
        }

        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");
        return new HandlerContext(req.Object, new ClientPrincipal { Claims = claims.ToArray() });
    }

    [Fact(DisplayName = "The display name is the one in the display name claim.")]
    public void name_is_read_from_the_claim()
    {
        // Arrange
        var name = _fixture.Create<string>();

        // Act
        var read = Context(name, "curate").CuratorDisplayName();

        // Assert
        read.Should().Be(name);
    }

    [Theory(DisplayName =
        "With no display name set there is no name: the account's name and email are never used instead.")]
    [InlineData(null)]
    [InlineData("  ")]
    public void no_claim_is_no_name(string? claim)
    {
        // Act
        var read = Context(claim, "curate").CuratorDisplayName();

        // Assert
        read.Should().BeNull();
    }

    [Fact(DisplayName = "A display name is capped at 80 characters.")]
    public void long_name_is_capped()
    {
        // Arrange
        var name = string.Concat(_fixture.CreateMany<Guid>(4).Select(x => x.ToString("N")));

        // Act
        var read = Context(name, "curate").CuratorDisplayName();

        // Assert
        read.Should().Be(name[..80]);
    }

    [Theory(DisplayName =
        "A discovery submit staged for a curator or supervised curator records their display name.")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task discovery_submit_records_the_name(bool supervised)
    {
        // Arrange
        var name = _fixture.Create<string>();
        DiscoverySubmitRequest? seen = null;
        var failed = new DiscoveryCurationSubmitResult(DiscoveryCurationSubmitStatus.Failed);
        var service = _mocker.GetMock<IDiscoveryCurationSubmitService>();
        service.Setup(x => x.SubmitAsync(It.IsAny<DiscoverySubmitRequest>(), It.IsAny<CancellationToken>()))
            .Callback<DiscoverySubmitRequest, CancellationToken>((x, _) => seen = x)
            .ReturnsAsync(failed);
        service.Setup(x => x.StageSupervisedAsync(It.IsAny<DiscoverySubmitRequest>(), It.IsAny<CancellationToken>()))
            .Callback<DiscoverySubmitRequest, CancellationToken>((x, _) => seen = x)
            .ReturnsAsync(failed);
        _mocker.Use(Options.Create(new SubmitStagingOptions { Enabled = true }));
        var permissions = supervised ? new[] { "curate", "curate:supervised" } : ["curate"];

        // Act
        await _mocker.CreateInstance<PostDiscoveryCurationHandler>()
            .Handle(Context(name, permissions), new DiscoverySubmitRequest(), CancellationToken.None);

        // Assert
        seen!.StagingSubmitter!.DisplayName.Should().Be(name);
    }

    [Fact(DisplayName = "A held supervised discovery submit is handed the submitter's display name.")]
    public async Task held_submit_is_given_the_name()
    {
        // Arrange
        var name = _fixture.Create<string>();
        var request = new DiscoverySubmitRequest();
        _mocker.Use(Options.Create(new SubmitStagingOptions()));
        _mocker.GetMock<IDiscoverySubmissionHoldService>()
            .Setup(x => x.HoldAsync(It.IsAny<DiscoverySubmitRequest>(), It.IsAny<string>(),
                It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DiscoverySubmissionHoldResult(DiscoverySubmissionHoldStatus.Failed));

        // Act
        await _mocker.CreateInstance<PostDiscoveryCurationHandler>()
            .Handle(Context(name, "curate", "curate:supervised"), request, CancellationToken.None);

        // Assert
        request.SubmitterDisplayName.Should().Be(name);
    }

    [Fact(DisplayName = "A staged link submit records the submitter's display name.")]
    public async Task link_submit_records_the_name()
    {
        // Arrange
        var name = _fixture.Create<string>();
        var request = new global::Api.Models.SubmitUrlRequest
        {
            Url = _fixture.Create<Uri>(), StageRequested = true
        };
        _mocker.Use(Options.Create(new SubmitStagingOptions { Enabled = true }));
        _mocker.GetMock<ISubmitUrlService>()
            .Setup(x => x.SubmitAsync(request, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SubmitUrlResult(SubmitUrlStatus.AlreadyAwaitingReview));

        // Act
        await _mocker.CreateInstance<PostSubmitUrlHandler>()
            .Handle(Context(name, "curate"), request, CancellationToken.None);

        // Assert
        request.StagingSubmitter!.DisplayName.Should().Be(name);
    }

    [Theory(DisplayName =
        "A staged item's submitter shows the stored display name, and has no displayName property when none was set.")]
    [InlineData(true)]
    [InlineData(false)]
    public void staged_read_model_shows_the_name(bool named)
    {
        // Arrange
        var name = named ? _fixture.Create<string>() : null;
        var item = new StagedSubmission
        {
            SubmittedUrl = _fixture.Create<Uri>(),
            Submitter = new StagedSubmissionSubmitter
            {
                Subject = _fixture.Create<string>(), Permission = "curate", DisplayName = name
            }
        };

        // Act
        var json = JsonSerializer.SerializeToElement(StagedSubmissionDto.From(item, includeSubmittedBy: true));

        // Assert
        var submittedBy = json.GetProperty("submittedBy");
        submittedBy.TryGetProperty("displayName", out var shown).Should().Be(named);
        if (named)
        {
            shown.GetString().Should().Be(name);
        }
    }

    [Fact(DisplayName = "The discovery submission list and detail show the submitter's stored display name.")]
    public void discovery_read_models_show_the_name()
    {
        // Arrange
        var name = _fixture.Create<string>();
        var submission = new DiscoverySubmission
        {
            SubmitterSubject = _fixture.Create<string>(), SubmitterDisplayName = name
        };

        // Act
        var summary = submission.ToSummaryDto();
        var detail = new DiscoverySubmissionDetail(submission, [],
            new Dictionary<Guid, DiscoveryPodcastInfo>(), false).ToDto();

        // Assert
        summary.SubmitterDisplayName.Should().Be(name);
        detail.SubmitterDisplayName.Should().Be(name);
    }
}
