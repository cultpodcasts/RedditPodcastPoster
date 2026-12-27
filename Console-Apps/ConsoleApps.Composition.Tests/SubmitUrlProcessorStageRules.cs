using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using RedditPodcastPoster.EntitySearchIndexer.Models;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.InternetArchive.Providers;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Staging;
using RedditPodcastPoster.UrlSubmission.Submitters;
using SubmitUrl;
using Xunit;

namespace ConsoleApps.Composition.Tests;

/// <summary><c>SubmitUrl --stage</c> processor wiring (#1689). All URLs are synthetic.</summary>
public class SubmitUrlProcessorStageRules
{
    private const string UrlText = "https://open.spotify.com/episode/synthetic1";
    private readonly Mock<IUrlSubmitter> _submitter = new();
    private readonly Mock<IEpisodeSearchIndexerService> _indexer = new();
    private readonly Mock<IStagedSubmissionService> _staging = new();

    private SubmitUrlProcessor Build(bool stagingEnabled = true) => new(
        _submitter.Object,
        Mock.Of<IEpisodeRepository>(),
        _indexer.Object,
        new SubmitUrlStager(_staging.Object,
            Options.Create(new SubmitStagingOptions { Enabled = stagingEnabled }),
            NullLogger<SubmitUrlStager>.Instance),
        new HttpClient(),
        Mock.Of<IInternetArchivePlayListProvider>(),
        NullLogger<SubmitUrlProcessor>.Instance);

    private void StageReturns(StageOutcome outcome) =>
        _staging.Setup(s => s.Stage(It.IsAny<Uri>(), It.IsAny<StagedSubmissionSubmitter>(),
                It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(outcome);

    private void IndexerSucceeds() =>
        _indexer.Setup(i => i.IndexEpisodes(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntitySearchIndexerResponse());

    [Fact(DisplayName =
        "An Immediate stage outcome (enrich of an existing episode) is persisted by the submit, so the processor " +
        "search-indexes that episode exactly as the non-stage path does.")]
    public async Task immediate_outcome_reaches_search_indexing()
    {
        // Arrange
        var episodeId = Guid.NewGuid();
        StageReturns(StageOutcome.Immediate(new SubmitResult(SubmitResultState.Enriched, SubmitResultState.None,
            Episode: new Episode { Id = episodeId })));
        IndexerSucceeds();

        // Act
        await Build().Process(new SubmitUrlRequest { Stage = true, UrlOrFile = UrlText });

        // Assert
        _indexer.Verify(i => i.IndexEpisodes(
            It.Is<IEnumerable<Guid>>(ids => ids.SequenceEqual(new[] { episodeId })),
            It.IsAny<CancellationToken>()), Times.Once);
        _submitter.VerifyNoOtherCalls();
    }

    [Fact(DisplayName =
        "A Staged outcome never calls IUrlSubmitter.Submit and never search-indexes, because nothing was persisted.")]
    public async Task staged_outcome_neither_submits_nor_indexes()
    {
        // Arrange
        StageReturns(StageOutcome.Staged(Guid.NewGuid()));

        // Act
        await Build().Process(new SubmitUrlRequest { Stage = true, UrlOrFile = UrlText });

        // Assert
        _submitter.VerifyNoOtherCalls();
        _indexer.VerifyNoOtherCalls();
    }

    [Fact(DisplayName =
        "--stage validation runs before any file or playlist read, so a refused --stage never touches the input " +
        "and nothing is submitted or staged.")]
    public async Task validate_runs_before_input_is_read()
    {
        // Arrange: staging is off and the file does not exist; Validate must fail first.
        var request = new SubmitUrlRequest
        {
            Stage = true, SubmitUrlsInFile = true, UrlOrFile = Path.Combine(Path.GetTempPath(), "missing-synthetic.txt")
        };

        // Act
        var act = () => Build(stagingEnabled: false).Process(request);

        // Assert
        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*submitStaging:Enabled*");
        _submitter.VerifyNoOtherCalls();
        _staging.VerifyNoOtherCalls();
    }
}
