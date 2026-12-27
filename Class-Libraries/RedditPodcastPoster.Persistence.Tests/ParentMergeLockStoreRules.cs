using System.Net;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Persistence.Lookups;

namespace RedditPodcastPoster.Persistence.Tests;

public class ParentMergeLockStoreRules
{
    private static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(10);
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly Guid _podcastId;
    private readonly Guid _mergeId;
    private readonly DateTime _now;
    private readonly string _theirETag;

    public ParentMergeLockStoreRules()
    {
        _podcastId = _fixture.CreateGuid();
        _mergeId = _fixture.CreateGuid();
        _now = _fixture.Create<DateTime>().ToUniversalTime();
        _theirETag = _fixture.Create<string>();
    }

    private void ArrangeHeldMarker(Guid mergeId, DateTime heartbeatUtc)
    {
        var container = _mocker.GetMock<Container>();
        container
            .Setup(c => c.CreateItemAsync(
                It.IsAny<ParentMergeLock>(), It.IsAny<PartitionKey?>(), It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new CosmosException("synthetic", HttpStatusCode.Conflict, 0, string.Empty, 0));
        var marker = new ParentMergeLock {MergeId = mergeId, HeartbeatUtc = heartbeatUtc};
        container
            .Setup(c => c.ReadItemAsync<ParentMergeLock>(
                It.IsAny<string>(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(Mock.Of<ItemResponse<ParentMergeLock>>(r => r.Resource == marker && r.ETag == _theirETag));
        container
            .Setup(c => c.ReplaceItemAsync(
                It.IsAny<ParentMergeLock>(), It.IsAny<string>(), It.IsAny<PartitionKey?>(),
                It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Mock.Of<ItemResponse<ParentMergeLock>>(r => r.ETag == _fixture.Create<string>()));
    }

    private Task<Persistence.Abstractions.Repositories.ParentMergeLockHandle?> Acquire() =>
        _mocker.CreateInstance<ParentMergeLockStore>().TryAcquire(_podcastId, _mergeId, _now, StaleAfter);

    [Fact(DisplayName = "A fresh marker of another merge refuses this one and is left as it is.")]
    public async Task fresh_marker_of_another_merge_refuses()
    {
        // Arrange
        ArrangeHeldMarker(_fixture.CreateGuid(), _now - StaleAfter / 2);

        // Act
        var handle = await Acquire();

        // Assert
        handle.Should().BeNull();
        _mocker.GetMock<Container>().Verify(c => c.ReplaceItemAsync(
            It.IsAny<ParentMergeLock>(), It.IsAny<string>(), It.IsAny<PartitionKey?>(),
            It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "The merge's own fresh marker is taken over with If-Match, so the worker follows the command.")]
    public async Task own_marker_is_taken_over()
    {
        // Arrange
        ArrangeHeldMarker(_mergeId, _now);

        // Act
        var handle = await Acquire();

        // Assert
        handle.Should().NotBeNull();
        _mocker.GetMock<Container>().Verify(c => c.ReplaceItemAsync(
            It.IsAny<ParentMergeLock>(), ParentMergeLock.IdFor(_podcastId).ToString(), It.IsAny<PartitionKey?>(),
            It.Is<ItemRequestOptions>(o => o.IfMatchEtag == _theirETag), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "A marker with no heartbeat for the stale window is taken over.")]
    public async Task stale_marker_is_taken_over()
    {
        // Arrange
        ArrangeHeldMarker(_fixture.CreateGuid(), _now - StaleAfter - TimeSpan.FromSeconds(1));

        // Act
        var handle = await Acquire();

        // Assert
        handle!.MergeId.Should().Be(_mergeId);
    }

    [Fact(DisplayName = "A merge marker never has the id of the kind-transfer marker, which is the podcast id.")]
    public void marker_id_differs_from_podcast_id()
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();

        // Act
        var id = ParentMergeLock.IdFor(podcastId);

        // Assert
        id.Should().NotBe(podcastId).And.NotBe(ParentIndexingLock.IdFor(podcastId));
    }
}
