using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using Xunit;

namespace Indexer.Tests.BusinessRules;

/// <summary>#1707: the one D1 sync client every write path uses (batching, retry, failure records).</summary>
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

    private D1SearchSyncClient Sut() =>
        new(_writer.Object, new ImmediateTimeProvider(), Mock.Of<ILogger<D1SearchSyncClient>>());

    /// <summary>Fires every timer at once, so retry backoff costs no real time in tests.</summary>
    private sealed class ImmediateTimeProvider : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            callback(state);
            return new NoopTimer();
        }

        private sealed class NoopTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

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

    private static D1SearchDocument Document(string id) => new()
    {
        Id = id,
        Title = "title",
        Release = DateTimeOffset.UtcNow,
        Duration = "00:10:00",
        ModifiedAt = 1
    };

    [Fact(DisplayName =
        "A D1 sync batch that fails once is retried and succeeds, so a transient Worker error does not lose the document " +
        "(up to three attempts in total).")]
    public async Task failed_batch_is_retried_and_succeeds()
    {
        // Arrange
        var calls = 0;
        _writer.Setup(w => w.Write(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                calls++;
                return calls == 1
                    ? new D1SearchWriteResult(true, false, 0, 0, 0, 0, "HTTP 503")
                    : new D1SearchWriteResult(true, true, 1, 0, 0, 0, null);
            });

        // Act
        var result = await Sut().UpsertDocuments([Document(_fixture.CreateGuid().ToString())], CancellationToken.None);

        // Assert
        calls.Should().Be(2);
        result.Succeeded.Should().BeTrue();
        result.Upserted.Should().Be(1);
        result.Failures.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A D1 document that still fails after the third attempt is recorded with its id, operation, attempt count, error " +
        "and UTC time, so a later retry can find it and see why it failed.")]
    public async Task document_failing_every_attempt_is_recorded()
    {
        // Arrange
        var id = _fixture.CreateGuid().ToString();
        _writer.Setup(w => w.Write(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new D1SearchWriteResult(true, false, 0, 0, 0, 0, "HTTP 503: unavailable"));

        // Act
        var result = await Sut().UpsertDocuments([Document(id)], CancellationToken.None);

        // Assert
        _writer.Verify(w => w.Write(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()),
            Times.Exactly(D1SearchSyncClient.MaxAttempts));
        result.Succeeded.Should().BeFalse();
        result.Upserted.Should().Be(0);
        var failure = result.Failures.Should().ContainSingle().Subject;
        failure.Id.Should().Be(id);
        failure.Operation.Should().Be(D1SearchSyncOperation.Upsert);
        failure.Attempts.Should().Be(D1SearchSyncClient.MaxAttempts);
        failure.Error.Should().Be("HTTP 503: unavailable");
        failure.FailedAtUtc.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact(DisplayName =
        "A D1 delete that still fails after the third attempt is recorded as a Delete failure with its id, attempt count and " +
        "error, so the removal can be found and replayed.")]
    public async Task delete_failing_every_attempt_is_recorded_as_delete()
    {
        // Arrange
        var id = _fixture.CreateGuid().ToString();
        _writer.Setup(w => w.Write(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new D1SearchWriteResult(true, false, 0, 0, 0, 0, "HTTP 500"));

        // Act
        var result = await Sut().DeleteDocuments([id], CancellationToken.None);

        // Assert
        _writer.Verify(w => w.Write(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()),
            Times.Exactly(D1SearchSyncClient.MaxAttempts));
        result.Deleted.Should().Be(0);
        var failure = result.Failures.Should().ContainSingle().Subject;
        failure.Id.Should().Be(id);
        failure.Operation.Should().Be(D1SearchSyncOperation.Delete);
        failure.Attempts.Should().Be(D1SearchSyncClient.MaxAttempts);
        failure.Error.Should().Be("HTTP 500");
    }

    [Fact(DisplayName =
        "A D1 delete that fails once and then succeeds is retried, so a transient Worker error does not leave a removed " +
        "playable in the search index.")]
    public async Task delete_failing_once_is_retried_and_succeeds()
    {
        // Arrange
        var id = _fixture.CreateGuid().ToString();
        var calls = 0;
        _writer.Setup(w => w.Write(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                calls++;
                return calls == 1
                    ? new D1SearchWriteResult(true, false, 0, 0, 0, 0, "HTTP 503")
                    : new D1SearchWriteResult(true, true, 0, 1, 0, 0, null);
            });

        // Act
        var result = await Sut().DeleteDocuments([id], CancellationToken.None);

        // Assert
        calls.Should().Be(2);
        result.Succeeded.Should().BeTrue();
        result.Deleted.Should().Be(1);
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
        _writer.Verify(w => w.Write(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()),
            Times.Never);
        upserts.Succeeded.Should().BeTrue();
        deletes.Failures.Should().BeEmpty();
    }
}
