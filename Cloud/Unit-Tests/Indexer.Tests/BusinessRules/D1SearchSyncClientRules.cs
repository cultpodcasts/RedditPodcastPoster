using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using Xunit;

namespace Indexer.Tests.BusinessRules;

/// <summary>#1707: the one D1 sync client every write path uses (batching, one send per batch, timeout, failure records).</summary>
public class D1SearchSyncClientRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly Mock<ID1SearchIndexWriter> _writer = new();
    private readonly List<int> _upsertBatches = [];
    private readonly List<int> _deleteBatches = [];

    public D1SearchSyncClientRules()
    {
        _writer.SetupGet(w => w.IsActive).Returns(true);
    }

    private D1SearchSyncClient Sut(TimeSpan? sendTimeout = null) =>
        new(_writer.Object, TimeProvider.System, Mock.Of<ILogger<D1SearchSyncClient>>(), sendTimeout);

    private void WriterReturns(D1SearchWriteResult result) =>
        _writer.Setup(w => w.Write(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);

    private void WriterSucceeds()
    {
        _writer.Setup(w => w.Write(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyCollection<D1SearchDocument>, IReadOnlyCollection<string>, CancellationToken>((u, d, _) =>
            {
                if (u.Count > 0)
                {
                    _upsertBatches.Add(u.Count);
                }

                if (d.Count > 0)
                {
                    _deleteBatches.Add(d.Count);
                }
            })
            .ReturnsAsync((IReadOnlyCollection<D1SearchDocument> u, IReadOnlyCollection<string> d, CancellationToken _) =>
                new D1SearchWriteResult(true, true, u.Count, d.Count, 0, 0, null));
    }

    private void VerifyWriterCalls(Times times) =>
        _writer.Verify(w => w.Write(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()),
            times);

    private static D1SearchDocument Document(string id) => new()
    {
        Id = id,
        Title = "title",
        Release = DateTimeOffset.UtcNow,
        Duration = "00:10:00",
        ModifiedAt = 1
    };

    [Fact(DisplayName =
        "A D1 sync batch the writer reports as failed is sent once by the client, because the writer's own single retry is the " +
        "only retry layer, so one batch costs at most two HTTP requests.")]
    public async Task failed_batch_is_sent_once_by_the_client()
    {
        // Arrange
        WriterReturns(new D1SearchWriteResult(true, false, 0, 0, 0, 0, "HTTP 503"));

        // Act
        var result = await Sut().UpsertDocuments([Document(_fixture.CreateGuid().ToString())], CancellationToken.None);

        // Assert
        VerifyWriterCalls(Times.Once());
        result.Succeeded.Should().BeFalse();
    }

    [Fact(DisplayName =
        "A D1 document whose batch is not confirmed is recorded with its id, operation, attempt count, error and UTC time, " +
        "so the failure can be found and replayed later.")]
    public async Task document_in_unconfirmed_batch_is_recorded()
    {
        // Arrange
        var id = _fixture.CreateGuid().ToString();
        WriterReturns(new D1SearchWriteResult(true, false, 0, 0, 0, 0, "HTTP 503: unavailable"));

        // Act
        var result = await Sut().UpsertDocuments([Document(id)], CancellationToken.None);

        // Assert
        result.Upserted.Should().Be(0);
        var failure = result.Failures.Should().ContainSingle().Subject;
        failure.Id.Should().Be(id);
        failure.Operation.Should().Be(D1SearchSyncOperation.Upsert);
        failure.Attempts.Should().Be(D1SearchSyncClient.SendsPerBatch);
        failure.Error.Should().Be("HTTP 503: unavailable");
        failure.FailedAtUtc.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact(DisplayName =
        "A D1 delete that is not confirmed is recorded as a Delete failure with its id, attempt count and error, so the " +
        "removal can be found and replayed.")]
    public async Task delete_not_confirmed_is_recorded_as_delete()
    {
        // Arrange
        var id = _fixture.CreateGuid().ToString();
        WriterReturns(new D1SearchWriteResult(true, false, 0, 0, 0, 0, "HTTP 500"));

        // Act
        var result = await Sut().DeleteDocuments([id], CancellationToken.None);

        // Assert
        VerifyWriterCalls(Times.Once());
        result.Deleted.Should().Be(0);
        var failure = result.Failures.Should().ContainSingle().Subject;
        failure.Id.Should().Be(id);
        failure.Operation.Should().Be(D1SearchSyncOperation.Delete);
        failure.Attempts.Should().Be(D1SearchSyncClient.SendsPerBatch);
        failure.Error.Should().Be("HTTP 500");
    }

    [Fact(DisplayName =
        "A D1 sync batch where the writer throws is sent once, is not rethrown, and is recorded as a failure, so a throwing " +
        "writer cannot break the move or transfer that called it.")]
    public async Task throwing_writer_is_sent_once_recorded_and_not_rethrown()
    {
        // Arrange
        var id = _fixture.CreateGuid().ToString();
        _writer.Setup(w => w.Write(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("writer exploded"));

        // Act
        var result = await Sut().UpsertDocuments([Document(id)], CancellationToken.None);

        // Assert
        VerifyWriterCalls(Times.Once());
        var failure = result.Failures.Should().ContainSingle().Subject;
        failure.Id.Should().Be(id);
        failure.Error.Should().Be("writer exploded");
    }

    [Fact(DisplayName =
        "A D1 send that runs past the send timeout is cancelled and recorded as a failure, so a slow D1 cannot hold the " +
        "request that called it.")]
    public async Task send_past_timeout_is_cancelled_and_recorded()
    {
        // Arrange
        var id = _fixture.CreateGuid().ToString();
        _writer.Setup(w => w.Write(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .Returns<IReadOnlyCollection<D1SearchDocument>, IReadOnlyCollection<string>, CancellationToken>(async (_, _, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return new D1SearchWriteResult(true, true, 1, 0, 0, 0, null);
            });

        // Act
        var result = await Sut(TimeSpan.FromMilliseconds(50)).UpsertDocuments([Document(id)], CancellationToken.None);

        // Assert
        VerifyWriterCalls(Times.Once());
        var failure = result.Failures.Should().ContainSingle().Subject;
        failure.Id.Should().Be(id);
        failure.Error.Should().Contain("did not finish within");
    }

    [Fact(DisplayName =
        "A failed batch does not drop the other batches: the rest of a 250-document upsert is still confirmed, and only the " +
        "failed batch's documents are recorded.")]
    public async Task failed_batch_does_not_drop_other_batches()
    {
        // Arrange
        var documents = Enumerable.Range(0, 250).Select(_ => Document(_fixture.CreateGuid().ToString())).ToArray();
        var calls = 0;
        _writer.Setup(w => w.Write(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyCollection<D1SearchDocument> u, IReadOnlyCollection<string> d, CancellationToken ct) =>
            {
                calls++;
                return calls == 1
                    ? new D1SearchWriteResult(true, false, 0, 0, 0, 0, "HTTP 503")
                    : new D1SearchWriteResult(true, true, u.Count, 0, 0, 0, null);
            });

        // Act
        var result = await Sut().UpsertDocuments(documents, CancellationToken.None);

        // Assert
        calls.Should().Be(3);
        result.Upserted.Should().Be(150);
        result.Failures.Select(f => f.Id).Should().Equal(documents.Take(100).Select(d => d.Id));
    }

    [Fact(DisplayName =
        "The upserted count is the number the writer confirmed, not the number of documents the client sent, so a count the " +
        "writer normalised away is not reported as upserted.")]
    public async Task upserted_count_is_the_writers_confirmed_count()
    {
        // Arrange
        WriterReturns(new D1SearchWriteResult(true, true, 1, 0, 0, 0, null));

        // Act
        var result = await Sut().UpsertDocuments(
            [Document(_fixture.CreateGuid().ToString()), Document(_fixture.CreateGuid().ToString())],
            CancellationToken.None);

        // Assert
        result.Upserted.Should().Be(1);
        result.Succeeded.Should().BeTrue();
    }

    [Fact(DisplayName =
        "A cancelled caller token propagates from the sync client before any send, while D1, network and Auth0 failures never do.")]
    public async Task cancelled_caller_token_propagates()
    {
        // Arrange
        WriterSucceeds();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        // Act
        var act = () => Sut().UpsertDocuments([Document(_fixture.CreateGuid().ToString())], cts.Token);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        VerifyWriterCalls(Times.Never());
    }

    [Fact(DisplayName =
        "The D1 sync client splits upserts into batches of at most 100 and deletes into batches of at most 1000, the " +
        "Worker's request limits.")]
    public async Task batches_respect_worker_request_limits()
    {
        // Arrange
        WriterSucceeds();
        var documents = Enumerable.Range(0, 250).Select(_ => Document(_fixture.CreateGuid().ToString())).ToArray();
        var deletes = Enumerable.Range(0, 1500).Select(_ => _fixture.CreateGuid().ToString()).ToArray();

        // Act
        var upserts = await Sut().UpsertDocuments(documents, CancellationToken.None);
        var removed = await Sut().DeleteDocuments(deletes, CancellationToken.None);

        // Assert
        _upsertBatches.Should().Equal(100, 100, 50);
        upserts.Upserted.Should().Be(250);
        _deleteBatches.Should().Equal(1000, 500);
        removed.Deleted.Should().Be(1500);
        removed.Succeeded.Should().BeTrue();
    }

    [Fact(DisplayName =
        "When the D1 sync is inactive the client sends nothing and records no failures, so Azure-only environments are " +
        "unaffected by the write paths.")]
    public async Task inactive_sync_sends_nothing_and_records_nothing()
    {
        // Arrange
        _writer.SetupGet(w => w.IsActive).Returns(false);

        // Act
        var upserts = await Sut().UpsertDocuments([Document(_fixture.CreateGuid().ToString())], CancellationToken.None);
        var deletes = await Sut().DeleteDocuments([_fixture.CreateGuid().ToString()], CancellationToken.None);

        // Assert
        VerifyWriterCalls(Times.Never());
        upserts.Succeeded.Should().BeTrue();
        deletes.Failures.Should().BeEmpty();
    }
}
