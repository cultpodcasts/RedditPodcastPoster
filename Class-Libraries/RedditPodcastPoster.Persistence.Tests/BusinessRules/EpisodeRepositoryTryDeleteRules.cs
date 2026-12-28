using System.Net;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Persistence.Repositories;

namespace RedditPodcastPoster.Persistence.Tests.BusinessRules;

public class EpisodeRepositoryTryDeleteRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly Episode _episode;

    public EpisodeRepositoryTryDeleteRules()
    {
        _episode = _fixture.CreateStoredEpisode(_fixture.CreatePodcast(), e => e.Removed = false);
        var read = Mock.Of<ItemResponse<Episode>>(r => r.Resource == _episode);
        _mocker.GetMock<Container>()
            .Setup(c => c.ReadItemAsync<Episode>(
                _episode.Id.ToString(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(read);
    }

    private void DeleteFailsWith(HttpStatusCode status) =>
        _mocker.GetMock<Container>()
            .Setup(c => c.DeleteItemAsync<Episode>(
                It.IsAny<string>(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new CosmosException("synthetic", status, 0, string.Empty, 0));

    [Fact(DisplayName = "A conditional delete sends the ETag the row was read with, so Cosmos refuses a changed row.")]
    public async Task delete_is_conditional_on_the_etag()
    {
        // Arrange
        var etag = _fixture.CreateShortTitle();
        var sut = _mocker.CreateInstance<EpisodeRepository>();

        // Act
        var deleted = await sut.TryDelete(_episode.PodcastId, _episode.Id, etag);

        // Assert
        deleted.Should().BeTrue();
        _mocker.GetMock<Container>().Verify(c => c.DeleteItemAsync<Episode>(
            _episode.Id.ToString(), It.IsAny<PartitionKey>(),
            It.Is<ItemRequestOptions>(o => o.IfMatchEtag == etag), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A row changed since it was read is not deleted, and nothing counted for it on the home page changes.")]
    public async Task changed_row_is_kept()
    {
        // Arrange
        DeleteFailsWith(HttpStatusCode.PreconditionFailed);
        var sut = _mocker.CreateInstance<EpisodeRepository>();

        // Act
        var deleted = await sut.TryDelete(_episode.PodcastId, _episode.Id, _fixture.CreateShortTitle());

        // Assert
        deleted.Should().BeFalse();
        _mocker.GetMock<ILookupRepository>().VerifyNoOtherCalls();
    }

    [Fact(DisplayName = "A row already gone counts as deleted.")]
    public async Task missing_row_counts_as_deleted()
    {
        // Arrange
        DeleteFailsWith(HttpStatusCode.NotFound);
        var sut = _mocker.CreateInstance<EpisodeRepository>();

        // Act
        var deleted = await sut.TryDelete(_episode.PodcastId, _episode.Id, _fixture.CreateShortTitle());

        // Assert
        deleted.Should().BeTrue();
    }
}
