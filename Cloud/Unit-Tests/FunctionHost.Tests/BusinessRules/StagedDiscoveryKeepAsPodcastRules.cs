using System.Linq.Expressions;
using Api.Models;
using Api.Services.Discovery;
using AutoFixture;
using FluentAssertions;
using FunctionHost.Tests.Api.Services.Discovery;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.UrlSubmission.Staging;
using Xunit;
using Podcast = RedditPodcastPoster.Models.Podcasts.Podcast;

namespace FunctionHost.Tests.BusinessRules;

/// <summary>#2284: with <c>submitStaging</c> on, the "Keep as podcast" answer given at accept time is not lost.</summary>
public class StagedDiscoveryKeepAsPodcastRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly DiscoveryResult _result;
    private readonly DiscoveryResultsDocument _document;

    public StagedDiscoveryKeepAsPodcastRules()
    {
        _result = new DiscoveryResult
        {
            Id = _fixture.Create<Guid>(),
            Urls = new DiscoveryResultUrls
            {
                Spotify = new Uri($"https://open.spotify.com/episode/{_fixture.Create<Guid>():N}")
            }
        };
        _document = new DiscoveryResultsDocument(DateTime.UtcNow, [_result]) { SearchSince = "1.00:00:00" };
        var results = _mocker.GetMock<IDiscoveryResultsService>();
        results.Setup(s => s.GetDocuments(It.IsAny<IEnumerable<Guid>>())).ReturnsAsync([_document]);
        results.Setup(s => s.GetDiscoveryResult(It.IsAny<DiscoverySubmitRequest>())).ReturnsAsync([_result]);
        results.Setup(s => s.TryClaimForProcessing(It.IsAny<Guid[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _mocker.GetMock<IPodcastRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<Podcast, bool>>>()))
            .Returns(NoPodcasts());
        _mocker.GetMock<IStagedSubmissionService>()
            .Setup(s => s.StageDiscovery(It.IsAny<Guid>(), It.IsAny<IReadOnlyList<Uri>>(),
                It.IsAny<StagedSubmissionSubmitter>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(StageOutcome.Staged(_fixture.Create<Guid>()));
    }

    private static async IAsyncEnumerable<Podcast> NoPodcasts()
    {
        await Task.CompletedTask;
        yield break;
    }

    private DiscoverySubmitRequest Request(string? kindDecision, bool supervised) => new()
    {
        DiscoveryResultsDocumentIds = [_document.Id],
        ResultIds = [_result.Id],
        KindDecisions = kindDecision == null
            ? null
            : new Dictionary<Guid, string> { [_result.Id] = kindDecision },
        StagingSubmitter = new StagedSubmissionSubmitter
        {
            Subject = _fixture.Create<string>(),
            Permission = supervised ? "curate:supervised" : "curate",
            Supervised = supervised
        }
    };

    private void VerifyStagedWithAnswer(bool keep) =>
        _mocker.GetMock<IStagedSubmissionService>().Verify(s => s.StageDiscovery(
            _result.Id, It.IsAny<IReadOnlyList<Uri>>(), It.IsAny<StagedSubmissionSubmitter>(),
            It.IsAny<IndexingContext>(), It.Is<SubmitOptions>(o => o.KeepAsPodcast == keep),
            It.IsAny<CancellationToken>()), Times.Once);

    private void VerifyDeclinedFilmsRemembered(Times times) =>
        _mocker.GetMock<IDiscoveryKindSuggester>().Verify(
            s => s.RememberKeptAsPodcastAsync(_result, It.IsAny<CancellationToken>()), times);

    [Theory(DisplayName =
        "With submitStaging on, a curator's accept passes the \"Keep as podcast\" answer to the staged item, and only that answer.")]
    [InlineData("continue", true)]
    [InlineData(null, false)]
    public async Task curator_answer_goes_to_the_staged_item(string? kindDecision, bool keep)
    {
        // Arrange
        var sut = _mocker.CreateDiscoveryCurationSubmitService(staging: true);

        // Act
        await sut.SubmitAsync(Request(kindDecision, supervised: false), CancellationToken.None);

        // Assert
        VerifyStagedWithAnswer(keep);
    }

    [Theory(DisplayName =
        "A supervised pick passes the \"Keep as podcast\" answer to the staged item, and writes nothing to the catalogue.")]
    [InlineData("continue", true)]
    [InlineData(null, false)]
    public async Task supervised_answer_goes_to_the_staged_item(string? kindDecision, bool keep)
    {
        // Arrange
        var sut = _mocker.CreateDiscoveryCurationSubmitService(staging: true);

        // Act
        await sut.StageSupervisedAsync(Request(kindDecision, supervised: true), CancellationToken.None);

        // Assert
        VerifyStagedWithAnswer(keep);
        VerifyDeclinedFilmsRemembered(Times.Never());
    }

    [Theory(DisplayName =
        "With submitStaging on, a curator's \"Keep as podcast\" answer is still remembered so the declined film is not offered again.")]
    [InlineData("continue", 1)]
    [InlineData(null, 0)]
    public async Task declined_film_is_still_remembered(string? kindDecision, int times)
    {
        // Arrange
        var sut = _mocker.CreateDiscoveryCurationSubmitService(staging: true);

        // Act
        var preflight = await sut.PreflightAsync(Request(kindDecision, supervised: false), CancellationToken.None);

        // Assert
        preflight.Should().BeNull();
        VerifyDeclinedFilmsRemembered(Times.Exactly(times));
    }
}
