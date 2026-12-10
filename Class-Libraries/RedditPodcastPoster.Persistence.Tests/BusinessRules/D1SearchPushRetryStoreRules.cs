using System.Net;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Search;
using RedditPodcastPoster.Persistence.Lookups;

namespace RedditPodcastPoster.Persistence.Tests.BusinessRules;

/// <summary>
/// #1715: the D1 push-retry queue items are written conditionally on the Cosmos ETag they were read with, so a write
/// that lost a race is detected instead of overwriting the other writer's item.
/// </summary>
public class D1SearchPushRetryStoreRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    private D1SearchPushRetryStore Store => _mocker.CreateInstance<D1SearchPushRetryStore>();

    private static CosmosException CosmosStatus(HttpStatusCode status) =>
        new("synthetic", status, 0, string.Empty, 0);

    private D1SearchPushRetry Queued(string? etag)
    {
        var operation = "Upsert";
        var documentId = _fixture.CreateGuid().ToString();
        return new D1SearchPushRetry
        {
            Id = D1SearchPushRetry.CreateId(operation, documentId),
            DocumentId = documentId,
            Operation = operation,
            ETag = etag
        };
    }

    [Fact(DisplayName =
        "A confirmed queue item is deleted only under the ETag it was read with, so a push re-queued since then is kept.")]
    public async Task delete_is_conditional_on_the_etag_the_item_was_read_with()
    {
        // Arrange
        var etag = _fixture.Create<string>();
        var record = Queued(etag);
        var id = record.Id.ToString();

        // Act
        var removed = await Store.DeleteIfUnchangedAsync(record);

        // Assert
        removed.Should().BeTrue();
        _mocker.GetMock<Container>().Verify(c => c.DeleteItemAsync<D1SearchPushRetry>(
            id,
            It.IsAny<PartitionKey>(),
            It.Is<ItemRequestOptions>(o => o.IfMatchEtag == etag),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A confirmed queue item whose ETag has changed since it was read is kept, and the delete reports that it was not removed.")]
    public async Task delete_that_fails_the_etag_precondition_keeps_the_newer_item()
    {
        // Arrange
        var record = Queued(_fixture.Create<string>());
        _mocker.GetMock<Container>()
            .Setup(c => c.DeleteItemAsync<D1SearchPushRetry>(
                It.IsAny<string>(),
                It.IsAny<PartitionKey>(),
                It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(CosmosStatus(HttpStatusCode.PreconditionFailed));

        // Act
        var removed = await Store.DeleteIfUnchangedAsync(record);

        // Assert
        removed.Should().BeFalse();
    }

    [Fact(DisplayName =
        "A confirmed queue item that is already gone counts as cleared, so a retry run that races another delete does not fail.")]
    public async Task delete_of_an_already_removed_item_counts_as_cleared()
    {
        // Arrange
        var record = Queued(_fixture.Create<string>());
        _mocker.GetMock<Container>()
            .Setup(c => c.DeleteItemAsync<D1SearchPushRetry>(
                It.IsAny<string>(),
                It.IsAny<PartitionKey>(),
                It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(CosmosStatus(HttpStatusCode.NotFound));

        // Act
        var removed = await Store.DeleteIfUnchangedAsync(record);

        // Assert
        removed.Should().BeTrue();
    }

    [Fact(DisplayName =
        "A queue item deleted without the ETag it was read with is refused, so a delete can never remove an item it did not read.")]
    public async Task delete_without_an_etag_is_refused()
    {
        // Arrange
        var record = Queued(etag: null);

        // Act
        var act = () => Store.DeleteIfUnchangedAsync(record);

        // Assert
        await act.Should().ThrowAsync<ArgumentException>();
        _mocker.GetMock<Container>().Verify(c => c.DeleteItemAsync<D1SearchPushRetry>(
            It.IsAny<string>(),
            It.IsAny<PartitionKey>(),
            It.IsAny<ItemRequestOptions>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "A queue item saved with the ETag it was read with is replaced only while that ETag still matches, and the save reports " +
        "that it was not written when another writer changed it first.")]
    public async Task save_of_a_read_item_is_conditional_and_reports_a_conflict()
    {
        // Arrange
        var etag = _fixture.Create<string>();
        var record = Queued(etag);
        _mocker.GetMock<Container>()
            .Setup(c => c.ReplaceItemAsync(
                It.IsAny<D1SearchPushRetry>(),
                It.IsAny<string>(),
                It.IsAny<PartitionKey?>(),
                It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(CosmosStatus(HttpStatusCode.PreconditionFailed));

        // Act
        var written = await Store.SaveAsync(record);

        // Assert
        written.Should().BeFalse();
        _mocker.GetMock<Container>().Verify(c => c.ReplaceItemAsync(
            It.IsAny<D1SearchPushRetry>(),
            record.Id.ToString(),
            It.IsAny<PartitionKey?>(),
            It.Is<ItemRequestOptions>(o => o.IfMatchEtag == etag),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A new queue item with no ETag is created, and the save reports a conflict when another writer created it first.")]
    public async Task save_of_a_new_item_creates_it_and_reports_a_conflict_when_it_already_exists()
    {
        // Arrange
        var record = Queued(etag: null);
        _mocker.GetMock<Container>()
            .Setup(c => c.CreateItemAsync(
                It.IsAny<D1SearchPushRetry>(),
                It.IsAny<PartitionKey?>(),
                It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(CosmosStatus(HttpStatusCode.Conflict));

        // Act
        var written = await Store.SaveAsync(record);

        // Assert
        written.Should().BeFalse();
        _mocker.GetMock<Container>().Verify(c => c.CreateItemAsync(
            It.Is<D1SearchPushRetry>(r => r.Id == record.Id),
            It.IsAny<PartitionKey?>(),
            It.IsAny<ItemRequestOptions>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }
}
