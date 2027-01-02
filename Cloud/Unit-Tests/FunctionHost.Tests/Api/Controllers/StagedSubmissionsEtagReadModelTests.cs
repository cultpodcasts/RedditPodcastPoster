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

/// <summary>The staged read model carries the ETag the write routes validate: an etag property on the single GET and on list items, plus an ETag header on the single GET (#1817).</summary>
public class StagedSubmissionsEtagReadModelTests
{
    private readonly AutoMocker _mocker = new();
    private string _storedEtag = "\"etag-v1\"";

    private StagedSubmissionsController Build()
    {
        _mocker.Use<Microsoft.Extensions.Logging.ILogger<StagedSubmissionsController>>(
            NullLogger<StagedSubmissionsController>.Instance);
        _mocker.Use(Options.Create(new HostingOptions { UserRoles = [] }));
        _mocker.Use(Options.Create(new SubmitStagingOptions { Enabled = true }));
        _mocker.Use(Options.Create(new IndexerOptions { ReleasedDaysAgo = 7 }));
        var claims = new List<ClientPrincipalClaim>
        {
            new() { Type = "permissions", Value = "supervise" },
            new() { Type = "permissions", Value = "curate" },
            new() { Type = ClaimTypes.NameIdentifier, Value = "sup|1" }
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

    private StagedSubmission Stored(Guid id) => new()
    {
        Id = id,
        SubmittedUrl = new Uri("https://open.spotify.com/show/abc"),
        Submitter = new StagedSubmissionSubmitter { Subject = "sub|9", Permission = "submit" },
        ETag = _storedEtag
    };

    /// <summary>A committer that, like the real optimistic-concurrency check, accepts only the stored ETag.</summary>
    private void SetupEtagCheckingWriteRoutes(Guid id)
    {
        _mocker.GetMock<IStagedSubmissionCommitter>()
            .Setup(c => c.ApproveSupervisorReview(id, It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<bool>(),
                It.IsAny<IndexingContext>(), It.IsAny<CancellationToken>()))
            .Returns((Guid _, string? etag, string _, bool _, IndexingContext _, CancellationToken _) =>
                Task.FromResult(StagedCommitOutcome.Of(etag == _storedEtag
                    ? StagedCommitOutcomeKind.Committed
                    : StagedCommitOutcomeKind.Conflict)));
        _mocker.GetMock<IStagedSubmissionBulkCommitter>()
            .Setup(b => b.ApproveSupervisorReviews(It.IsAny<string>(), It.IsAny<bool>(),
                It.IsAny<IReadOnlyList<StagedBulkApproveRequestItem>>(), It.IsAny<IndexingContext>(),
                It.IsAny<CancellationToken>()))
            .Returns((string _, bool _, IReadOnlyList<StagedBulkApproveRequestItem> items, IndexingContext _,
                CancellationToken _) => Task.FromResult<IReadOnlyList<StagedBulkApproveItem>>(items
                .Select(i => new StagedBulkApproveItem(i.Id, StagedCommitOutcome.Of(i.ETag == _storedEtag
                    ? StagedCommitOutcomeKind.Committed
                    : StagedCommitOutcomeKind.Conflict)))
                .ToArray()));
    }

    private void SetupGet(Guid id) =>
        _mocker.GetMock<IStagedSubmissionService>()
            .Setup(s => s.Get(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Stored(id));

    private static async Task<JsonDocument> ReadBody(HttpResponseData result)
    {
        result.Body.Position = 0;
        using var reader = new StreamReader(result.Body, leaveOpen: true);
        return JsonDocument.Parse(await reader.ReadToEndAsync());
    }

    private async Task<(string Header, string Property)> GetEtag(StagedSubmissionsController sut, Guid id)
    {
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");
        var result = await sut.GetById(req.Object, id, req.Object.FunctionContext, CancellationToken.None);
        result.StatusCode.Should().Be(HttpStatusCode.OK);
        using var doc = await ReadBody(result);
        return (result.Headers.GetValues("ETag").Single(), doc.RootElement.GetProperty("etag").GetString()!);
    }

    private static Task<HttpResponseData> Approve(StagedSubmissionsController sut, Guid id, string ifMatch)
    {
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");
        req.Object.Headers.Add("If-Match", ifMatch);
        return sut.Approve(req.Object, id, req.Object.FunctionContext, CancellationToken.None);
    }

    private static Task<HttpResponseData> BulkApprove(StagedSubmissionsController sut, Guid id, string etag)
    {
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");
        return sut.BulkApprove(req.Object,
            new StagedSubmissionBulkApproveRequest
            {
                Items = [new StagedSubmissionBulkApproveRequestItem { Id = id, ETag = etag }]
            },
            req.Object.FunctionContext, CancellationToken.None);
    }

    [Fact(DisplayName =
        "The ETag a GET of a staged item returns, in the ETag header and the etag property, is the value approve accepts as If-Match and bulk-approve accepts as items[].etag.")]
    public async Task get_etag_round_trips_into_approve_and_bulk_approve()
    {
        // Arrange
        var id = Guid.NewGuid();
        SetupGet(id);
        SetupEtagCheckingWriteRoutes(id);
        var sut = Build();

        // Act
        var (header, property) = await GetEtag(sut, id);
        var approved = await Approve(sut, id, header);
        var bulk = await BulkApprove(sut, id, property);

        // Assert
        header.Should().Be(_storedEtag);
        property.Should().Be(header);
        approved.StatusCode.Should().Be(HttpStatusCode.Accepted);
        using var doc = await ReadBody(bulk);
        doc.RootElement.GetProperty("items")[0].GetProperty("committed").GetBoolean().Should().BeTrue();
    }

    [Fact(DisplayName =
        "A staged item's ETag read before the item changed is a Conflict on approve (412) and on bulk-approve (not committed), so a stale read cannot approve a changed item.")]
    public async Task stale_etag_is_a_conflict()
    {
        // Arrange
        var id = Guid.NewGuid();
        SetupGet(id);
        SetupEtagCheckingWriteRoutes(id);
        var sut = Build();
        var (stale, _) = await GetEtag(sut, id);
        _storedEtag = "\"etag-v2\"";

        // Act
        var approved = await Approve(sut, id, stale);
        var bulk = await BulkApprove(sut, id, stale);

        // Assert
        approved.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
        using var doc = await ReadBody(bulk);
        var item = doc.RootElement.GetProperty("items")[0];
        item.GetProperty("committed").GetBoolean().Should().BeFalse();
        item.GetProperty("result").GetProperty("outcome").GetString().Should().Be("Conflict");
    }

    [Fact(DisplayName =
        "Every item in the staged list carries its own etag property, the value the write routes validate, so a list alone can feed bulk-approve.")]
    public async Task list_items_carry_etag()
    {
        // Arrange
        var first = Stored(Guid.NewGuid());
        var second = Stored(Guid.NewGuid());
        second.ETag = "\"etag-other\"";
        _mocker.GetMock<IStagedSubmissionService>()
            .Setup(s => s.List(It.IsAny<StagedSubmissionState?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<StagedSubmission> { first, second });
        var sut = Build();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");
        req.Setup(r => r.Query).Returns(new System.Collections.Specialized.NameValueCollection());

        // Act
        var result = await sut.List(req.Object, req.Object.FunctionContext, CancellationToken.None);

        // Assert
        using var doc = await ReadBody(result);
        doc.RootElement.EnumerateArray().Select(e => e.GetProperty("etag").GetString())
            .Should().Equal(first.ETag, second.ETag);
    }
}
