using Api.Services.SubmitUrl;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.EntitySearchIndexer.Models;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Search.Models;
using Xunit;

namespace FunctionHost.Tests.Api.Services.SubmitUrl;

/// <summary>The host's post-commit podcast episode upload (#1684 step 4, #1700 review): same call as a direct submit.</summary>
public class StagedSubmissionSearchUploaderRules
{
    private readonly AutoMocker _mocker = new();

    private Mock<IEpisodeSearchIndexerService> Indexer() => _mocker.GetMock<IEpisodeSearchIndexerService>();

    [Fact(DisplayName =
        "a committed podcast episode is indexed by its id through the episode indexer, and is reported uploaded when the indexer executes the request")]
    public async Task PodcastEpisodeIsIndexedByIdAndReportedUploaded()
    {
        // Arrange
        var episodeId = Guid.NewGuid();
        Indexer()
            .Setup(x => x.IndexEpisode(episodeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntitySearchIndexerResponse { IndexerState = IndexerState.Executed });
        var sut = _mocker.CreateInstance<StagedSubmissionSearchUploader>();

        // Act
        var uploaded = await sut.UploadPodcastEpisodeAsync(episodeId, CancellationToken.None);

        // Assert
        uploaded.Should().BeTrue();
        Indexer().Verify(x => x.IndexEpisode(episodeId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "a committed podcast episode the indexer cannot find is reported not uploaded and is not thrown")]
    public async Task PodcastEpisodeNotFoundIsReportedNotUploaded()
    {
        // Arrange
        var episodeId = Guid.NewGuid();
        Indexer()
            .Setup(x => x.IndexEpisode(episodeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntitySearchIndexerResponse { EpisodeIndexRequestState = EpisodeIndexRequestState.EpisodeNotFound });
        var sut = _mocker.CreateInstance<StagedSubmissionSearchUploader>();

        // Act
        var uploaded = await sut.UploadPodcastEpisodeAsync(episodeId, CancellationToken.None);

        // Assert
        uploaded.Should().BeFalse();
    }

    [Fact(DisplayName =
        "a committed podcast episode whose indexer call throws is caught, logged and reported not uploaded")]
    public async Task PodcastEpisodeIndexerExceptionIsCaught()
    {
        // Arrange
        var episodeId = Guid.NewGuid();
        Indexer()
            .Setup(x => x.IndexEpisode(episodeId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("search unavailable"));
        var sut = _mocker.CreateInstance<StagedSubmissionSearchUploader>();

        // Act
        var uploaded = await sut.UploadPodcastEpisodeAsync(episodeId, CancellationToken.None);

        // Assert
        uploaded.Should().BeFalse();
    }
}
