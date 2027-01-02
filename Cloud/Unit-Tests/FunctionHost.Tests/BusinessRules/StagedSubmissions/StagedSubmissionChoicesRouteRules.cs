using System.Net;
using System.Security.Claims;
using Api.Configuration;
using Api.Controllers;
using Api.Dtos;
using Api.Factories;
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
using RedditPodcastPoster.UrlSubmission.Staging;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.StagedSubmissions;

/// <summary>PUT StagedSubmissions/{id}/choices and the item's <c>choices</c> (#2253).</summary>
public class StagedSubmissionChoicesRouteRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private StagedSubmissionActor? _actor;

    private StagedSubmissionsController Build(params string[] permissions)
    {
        _mocker.Use(Options.Create(new HostingOptions { UserRoles = [] }));
        _mocker.Use(Options.Create(new SubmitStagingOptions { Enabled = true }));
        _mocker.Use(Options.Create(new IndexerOptions { ReleasedDaysAgo = 7 }));
        _mocker.GetMock<IClientPrincipalFactory>()
            .Setup(x => x.CreateAsync(It.IsAny<HttpRequestData>()))
            .ReturnsAsync(new ClientPrincipal
            {
                Claims = permissions
                    .Select(x => new ClientPrincipalClaim { Type = "permissions", Value = x })
                    .Append(new ClientPrincipalClaim
                        { Type = ClaimTypes.NameIdentifier, Value = _fixture.Create<string>() })
                    .ToList()
            });
        _mocker.GetMock<IMemoryProbeOrchestrator>()
            .Setup(x => x.Start(It.IsAny<string>()))
            .Returns(_mocker.GetMock<IMemoryProbeScope>().Object);
        _mocker.GetMock<IStagedSubmissionChoicesService>()
            .Setup(x => x.Set(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<StagedSubmissionChoices>(),
                It.IsAny<StagedSubmissionActor>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, string, StagedSubmissionChoices, StagedSubmissionActor, CancellationToken>(
                (_, _, _, actor, _) => _actor = actor)
            .ReturnsAsync(new SetChoicesResult(SetChoicesOutcome.Saved));
        _mocker.GetMock<global::Api.Services.Discovery.IStagedDiscoveryCardReader>()
            .Setup(x => x.Read(It.IsAny<IReadOnlyCollection<RedditPodcastPoster.Models.StagedSubmissions.StagedSubmission>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, global::Api.Dtos.StagedSubmissionDiscoveryDto>());
        return _mocker.CreateInstance<StagedSubmissionsController>();
    }

    private HttpRequestData Request(bool ifMatch = true)
    {
        var (req, _) = HttpTestHelpers.CreateRequestResponse("PUT");
        var headers = new HttpHeadersCollection();
        if (ifMatch)
        {
            headers.Add("If-Match", $"\"{_fixture.Create<string>()}\"");
        }

        req.Setup(x => x.Headers).Returns(headers);
        return req.Object;
    }

    [Theory(DisplayName =
        "saving choices answers 202, and a supervised curator is passed to the service as not being a curator")]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task saving_passes_the_actor(bool supervised, bool isCurator)
    {
        // Arrange
        var sut = Build(supervised ? ["curate", "curate:supervised"] : ["curate"]);
        var req = Request();

        // Act
        var response = await sut.SetChoices(req, _fixture.Create<Guid>(),
            new StagedSubmissionChoicesDto { KeepAsPodcast = true }, req.FunctionContext, CancellationToken.None);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        _actor!.IsCurator.Should().Be(isCurator);
    }

    [Fact(DisplayName = "saving choices without If-Match is refused with 428 and nothing is saved")]
    public async Task if_match_is_required()
    {
        // Arrange
        var sut = Build("curate");
        var req = Request(ifMatch: false);

        // Act
        var response = await sut.SetChoices(req, _fixture.Create<Guid>(),
            new StagedSubmissionChoicesDto { KeepAsPodcast = true }, req.FunctionContext, CancellationToken.None);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.PreconditionRequired);
        _actor.Should().BeNull();
    }

    [Fact(DisplayName = "the staged item's read model carries the saved choices")]
    public void read_model_carries_choices()
    {
        // Arrange
        var choices = new StagedSubmissionChoices
        {
            KeepAsPodcast = true,
            AddSubjects = [_fixture.Create<string>()],
            SearchTerms = [_fixture.Create<string>()],
            Language = "en"
        };
        var submission = new StagedSubmission
        {
            Id = _fixture.Create<Guid>(),
            SubmittedUrl = _fixture.Create<Uri>(),
            Submitter = new StagedSubmissionSubmitter
                { Subject = _fixture.Create<string>(), Permission = "submit" },
            Scraped = new StagedSubmissionScrapedItem(),
            Choices = choices
        };

        // Act
        var dto = StagedSubmissionDto.From(submission);

        // Assert
        dto.Choices.Should().BeEquivalentTo(choices, o => o.ExcludingMissingMembers());
    }
}
