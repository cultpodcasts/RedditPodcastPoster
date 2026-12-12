using System.Linq.Expressions;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using Api.Models;
using Api.Services.Discovery;
using RedditPodcastPoster.EntitySearchIndexer.Models;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Staging;
using RedditPodcastPoster.UrlSubmission.Submitters;
using Xunit;
using Episode = RedditPodcastPoster.Models.Episodes.Episode;
using Podcast = RedditPodcastPoster.Models.Podcasts.Podcast;

namespace FunctionHost.Tests.Api.Services.Discovery;

/// <summary>
/// S9 (#1686): with <c>submitStaging</c> on, a discovery submit stages one document per result and writes nothing to the
/// catalogue; with it off, today's ingest is unchanged. All ids and URLs are synthetic.
/// </summary>
public class DiscoveryCurationStagingRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private IReadOnlyList<DiscoveryResult> _results = [];

    public DiscoveryCurationStagingRules()
    {
        _mocker.GetMock<IDiscoveryResultsService>()
            .Setup(s => s.TryClaimForProcessing(It.IsAny<Guid[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _mocker.GetMock<IDiscoveryResultsService>()
            .Setup(s => s.GetDiscoveryResult(It.IsAny<DiscoverySubmitRequest>()))
            .ReturnsAsync(() => _results);
        _mocker.GetMock<IEpisodeSearchIndexerService>()
            .Setup(s => s.IndexEpisodes(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntitySearchIndexerResponse());
        _mocker.GetMock<IDiscoveryUrlSubmitter>()
            .Setup(s => s.Submit(It.IsAny<DiscoveryResult>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(new DiscoverySubmitResult(DiscoverySubmitResultState.NoUrls));
        _mocker.GetMock<IPodcastRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<Podcast, bool>>>()))
            .Returns(Items<Podcast>());
        _mocker.GetMock<IEpisodeRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<Episode, bool>>>()))
            .Returns(Items<Episode>());
    }

    private static async IAsyncEnumerable<T> Items<T>(params T[] items)
    {
        foreach (var item in items)
        {
            yield return item;
        }

        await Task.CompletedTask;
    }

    private static StagedSubmissionSubmitter Submitter() =>
        new() { Subject = "synthetic|curator", Permission = "curate" };

    private DiscoveryResult OneResult()
    {
        var result = new DiscoveryResult
        {
            Id = _fixture.CreateGuid(),
            Urls = new DiscoveryResultUrls
            {
                Spotify = new Uri("https://open.spotify.com/episode/synthetic1"),
                Apple = new Uri("https://podcasts.apple.com/gb/podcast/synthetic/id1?i=2"),
                YouTube = new Uri("https://www.youtube.com/watch?v=synthetic01")
            }
        };
        _results = [result];
        return result;
    }

    private DiscoverySubmitRequest Request(DiscoveryResult result, StagedSubmissionSubmitter? submitter) => new()
    {
        DiscoveryResultsDocumentIds = [_fixture.CreateGuid()],
        ResultIds = [result.Id],
        StagingSubmitter = submitter
    };

    private void StageReturns(StageOutcome outcome) =>
        _mocker.GetMock<IStagedSubmissionService>()
            .Setup(s => s.StageDiscovery(It.IsAny<Guid>(), It.IsAny<IReadOnlyList<Uri>>(),
                It.IsAny<StagedSubmissionSubmitter>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(outcome);

    private void VerifyNothingIngested() =>
        _mocker.GetMock<IDiscoveryUrlSubmitter>().Verify(
            s => s.Submit(It.IsAny<DiscoveryResult>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()),
            Times.Never);

    [Fact(DisplayName =
        "With submitStaging on, a discovery submit stages the result with all its URLs, its id and the submitter, ingests nothing, and reports Staged with the staged id.")]
    public async Task flag_on_stages_instead_of_ingesting()
    {
        // Arrange
        var discovery = OneResult();
        var stagedId = _fixture.CreateGuid();
        StageReturns(StageOutcome.Staged(stagedId));
        var submitter = Submitter();
        var sut = _mocker.CreateDiscoveryCurationSubmitService(staging: true);

        // Act
        var result = await sut.SubmitAsync(Request(discovery, submitter), CancellationToken.None);

        // Assert
        result.Status.Should().Be(DiscoveryCurationSubmitStatus.Ok);
        var item = result.Outcome!.Results.Should().ContainSingle().Subject;
        item.Message.Should().Be(DiscoverySubmitItemOutcomeMessages.Staged);
        item.StagedSubmissionId.Should().Be(stagedId);
        item.EpisodeId.Should().BeNull();
        VerifyNothingIngested();
        _mocker.GetMock<IStagedSubmissionService>().Verify(s => s.StageDiscovery(
            discovery.Id,
            It.Is<IReadOnlyList<Uri>>(urls => urls.Count == 3 && urls[0] == discovery.Urls.Spotify),
            submitter, It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "With submitStaging off, a discovery submit ingests as before and stages nothing.")]
    public async Task flag_off_ingests_and_stages_nothing()
    {
        // Arrange
        var discovery = OneResult();
        var sut = _mocker.CreateDiscoveryCurationSubmitService(staging: false);

        // Act
        await sut.SubmitAsync(Request(discovery, Submitter()), CancellationToken.None);

        // Assert
        _mocker.GetMock<IDiscoveryUrlSubmitter>().Verify(
            s => s.Submit(discovery, It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()), Times.AtLeastOnce);
        _mocker.GetMock<IStagedSubmissionService>().Verify(s => s.StageDiscovery(
            It.IsAny<Guid>(), It.IsAny<IReadOnlyList<Uri>>(), It.IsAny<StagedSubmissionSubmitter>(),
            It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "With submitStaging on and no submitter, the item is an error: it is never ingested as a fallback, because staging is the only path with the flag on.")]
    public async Task flag_on_without_a_submitter_is_an_error_not_an_ingest()
    {
        // Arrange
        var discovery = OneResult();
        var sut = _mocker.CreateDiscoveryCurationSubmitService(staging: true);

        // Act
        var result = await sut.SubmitAsync(Request(discovery, null), CancellationToken.None);

        // Assert
        var item = result.Outcome!.Results.Should().ContainSingle().Subject;
        item.Message.Should().Be(DiscoverySubmitItemOutcomeMessages.Error);
        item.StagedSubmissionId.Should().BeNull();
        result.Outcome.ErrorsOccurred.Should().BeTrue();
        VerifyNothingIngested();
    }

    [Theory(DisplayName =
        "A result whose URL an active staged item already holds links to that item (Staged, same id) instead of staging a second one.")]
    [InlineData(StageOutcomeKind.AlreadyStaged)]
    [InlineData(StageOutcomeKind.StagedByOther)]
    public async Task duplicate_links_to_the_existing_staged_item(StageOutcomeKind kind)
    {
        // Arrange
        var discovery = OneResult();
        var existing = _fixture.CreateGuid();
        StageReturns(kind == StageOutcomeKind.AlreadyStaged
            ? StageOutcome.AlreadyStaged(existing)
            : StageOutcome.ByOther(existing));
        var sut = _mocker.CreateDiscoveryCurationSubmitService(staging: true);

        // Act
        var result = await sut.SubmitAsync(Request(discovery, Submitter()), CancellationToken.None);

        // Assert
        var item = result.Outcome!.Results.Should().ContainSingle().Subject;
        item.Message.Should().Be(DiscoverySubmitItemOutcomeMessages.Staged);
        item.StagedSubmissionId.Should().Be(existing);
    }

    [Fact(DisplayName =
        "A result the stage path rejects is an error carrying the rejection message, and is not ingested.")]
    public async Task rejected_stage_is_an_error()
    {
        // Arrange
        var discovery = OneResult();
        StageReturns(StageOutcome.Rejected("synthetic rejection reason"));
        var sut = _mocker.CreateDiscoveryCurationSubmitService(staging: true);

        // Act
        var result = await sut.SubmitAsync(Request(discovery, Submitter()), CancellationToken.None);

        // Assert
        var item = result.Outcome!.Results.Should().ContainSingle().Subject;
        item.Message.Should().Be(DiscoverySubmitItemOutcomeMessages.Error);
        item.Error.Should().Be("synthetic rejection reason");
        VerifyNothingIngested();
    }

    [Fact(DisplayName =
        "With submitStaging on, the preflight asks nothing up front and probes nothing, because language, identity and kind are decided on the staged document.")]
    public async Task flag_on_preflight_asks_nothing()
    {
        // Arrange
        var discovery = OneResult();
        var sut = _mocker.CreateDiscoveryCurationSubmitService(staging: true);

        // Act
        var preflight = await sut.PreflightAsync(Request(discovery, Submitter()), CancellationToken.None);

        // Assert
        preflight.Should().BeNull();
        VerifyNothingIngested();
    }

    [Fact(DisplayName =
        "A cancelled item is dropped and the remaining items are still staged for the same submitter, because dropping a cancelled item must not lose the submitter.")]
    public async Task cancel_keeps_the_submitter_for_the_remaining_items()
    {
        // Arrange
        var kept = OneResult();
        var cancelled = new DiscoveryResult { Id = _fixture.CreateGuid(), Urls = kept.Urls };
        _results = [kept];
        StageReturns(StageOutcome.Staged(_fixture.CreateGuid()));
        var submitter = Submitter();
        var request = new DiscoverySubmitRequest
        {
            DiscoveryResultsDocumentIds = [_fixture.CreateGuid()],
            ResultIds = [kept.Id, cancelled.Id],
            LanguageDecisions = new Dictionary<Guid, string> { [cancelled.Id] = "cancel" },
            StagingSubmitter = submitter
        };
        var sut = _mocker.CreateDiscoveryCurationSubmitService(staging: true);

        // Act
        var result = await sut.SubmitAsync(request, CancellationToken.None);

        // Assert
        result.Outcome!.Results.Should().ContainSingle().Which.Message
            .Should().Be(DiscoverySubmitItemOutcomeMessages.Staged);
        _mocker.GetMock<IStagedSubmissionService>().Verify(s => s.StageDiscovery(
            kept.Id, It.IsAny<IReadOnlyList<Uri>>(), submitter, It.IsAny<IndexingContext>(),
            It.IsAny<SubmitOptions>(), It.IsAny<CancellationToken>()), Times.Once);
    }
}
