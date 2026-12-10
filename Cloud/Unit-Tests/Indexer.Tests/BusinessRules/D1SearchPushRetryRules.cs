using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using Indexer.Tests.Fakes;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Search;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using Xunit;

namespace Indexer.Tests.BusinessRules;

/// <summary>
/// #1709: a D1 push that is not confirmed is queued durably, retried once it is due, cleared when a retry succeeds,
/// and abandoned (and logged) at the max attempts. The collaborators are the real sync client, recorder and retry
/// service, with an in-memory queue and a mocked writer and catalogue.
/// </summary>
public class D1SearchPushRetryRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly InMemoryD1SearchPushRetryStore _store = new();
    private readonly Mock<ID1SearchIndexWriter> _writer = new();
    private readonly Mock<ID1SearchCatalogue> _catalogue = new();
    private readonly Mock<ILogger<D1SearchPushFailureRecorder>> _recorderLogger = new();

    public D1SearchPushRetryRules()
    {
        _writer.SetupGet(w => w.IsActive).Returns(true);
    }

    private D1SearchPushFailureRecorder Recorder() =>
        new(_store, TimeProvider.System, _recorderLogger.Object);

    private D1SearchSyncClient SyncClient() =>
        new(_writer.Object, TimeProvider.System, Mock.Of<ILogger<D1SearchSyncClient>>(), null, Recorder());

    private D1SearchPushRetryService RetryService() =>
        new(_store, _catalogue.Object, SyncClient(), Recorder(), _writer.Object, TimeProvider.System,
            Mock.Of<ILogger<D1SearchPushRetryService>>());

    private void WriterFails() =>
        _writer.Setup(w => w.Write(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new D1SearchWriteResult(true, false, 0, 0, 0, 0, "HTTP 503"));

    private void WriterSucceeds() =>
        _writer.Setup(w => w.Write(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyCollection<D1SearchDocument> u, IReadOnlyCollection<string> d, CancellationToken _) =>
                new D1SearchWriteResult(true, true, u.Count, d.Count, 0, 0, null));

    private void CatalogueHolds(string id, D1SearchDocument document) =>
        _catalogue.Setup(c => c.ReadByIds(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .Returns(ToAsync(new D1SearchCandidate(id, document)));

    private static D1SearchDocument Document(string id) => new()
    {
        Id = id,
        Title = "title",
        Release = DateTimeOffset.UtcNow,
        Duration = "00:10:00",
        ModifiedAt = 1
    };

    private static async IAsyncEnumerable<D1SearchCandidate> ToAsync(params D1SearchCandidate[] candidates)
    {
        foreach (var candidate in candidates)
        {
            yield return candidate;
        }

        await Task.CompletedTask;
    }

    [Fact(DisplayName =
        "A D1 push the writer does not confirm is queued with its document id, operation, error class, attempt count and " +
        "next attempt time, so the retry job can find and re-send it.")]
    public async Task failed_push_is_queued_with_its_retry_details()
    {
        // Arrange
        WriterFails();
        var id = _fixture.CreateGuid().ToString();

        // Act
        await SyncClient().UpsertDocuments([Document(id)], CancellationToken.None);

        // Assert
        var queued = _store.Single();
        queued.DocumentId.Should().Be(id);
        queued.Operation.Should().Be(nameof(D1SearchSyncOperation.Upsert));
        queued.ErrorClass.Should().Be("WriterFailed");
        queued.Attempts.Should().Be(1);
        queued.Status.Should().Be(D1SearchPushRetryStatus.Pending);
        queued.NextAttemptUtc.Should().BeAfter(DateTime.UtcNow.AddMinutes(-1));
    }

    [Fact(DisplayName =
        "A queued D1 push is first retried five minutes after its failure, the wait doubles after each further failed " +
        "send, and it is capped at six hours.")]
    public void retry_delay_starts_at_five_minutes_doubles_and_is_capped_at_six_hours()
    {
        // Arrange
        var first = TimeSpan.FromMinutes(5);
        var capped = TimeSpan.FromHours(6);

        // Act
        var afterFirstFailure = D1SearchPushRetryPolicy.DelayAfter(1);
        var afterSecondFailure = D1SearchPushRetryPolicy.DelayAfter(2);
        var afterManyFailures = D1SearchPushRetryPolicy.DelayAfter(40);

        // Assert
        afterFirstFailure.Should().Be(first);
        afterSecondFailure.Should().Be(first * 2);
        afterManyFailures.Should().Be(capped);
    }

    [Fact(DisplayName =
        "A queued D1 push that the retry job sends successfully is removed from the queue, so the document is not " +
        "retried again.")]
    public async Task retry_that_succeeds_clears_the_queued_push()
    {
        // Arrange
        var id = _fixture.CreateGuid().ToString();
        _store.Seed(new D1SearchPushRetry
        {
            DocumentId = id,
            Operation = nameof(D1SearchSyncOperation.Upsert),
            Attempts = 1,
            Status = D1SearchPushRetryStatus.Pending,
            NextAttemptUtc = DateTime.UtcNow.AddMinutes(-1)
        });
        CatalogueHolds(id, Document(id));
        WriterSucceeds();

        // Act
        var result = await RetryService().RetryDue(CancellationToken.None);

        // Assert
        result.Succeeded.Should().Be(1);
        _store.Items.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A queued D1 push that fails again on retry keeps its item, with the attempt count increased and the next " +
        "attempt pushed back, so the document is not lost.")]
    public async Task retry_that_fails_again_keeps_the_item_and_pushes_the_next_attempt_back()
    {
        // Arrange
        var id = _fixture.CreateGuid().ToString();
        _store.Seed(new D1SearchPushRetry
        {
            DocumentId = id,
            Operation = nameof(D1SearchSyncOperation.Upsert),
            Attempts = 2,
            Status = D1SearchPushRetryStatus.Pending,
            NextAttemptUtc = DateTime.UtcNow.AddMinutes(-1)
        });
        CatalogueHolds(id, Document(id));
        WriterFails();

        // Act
        var result = await RetryService().RetryDue(CancellationToken.None);

        // Assert
        result.Failed.Should().Be(1);
        var queued = _store.Single();
        queued.Attempts.Should().Be(3);
        queued.Status.Should().Be(D1SearchPushRetryStatus.Pending);
        queued.NextAttemptUtc.Should().BeAfter(DateTime.UtcNow);
    }

    [Fact(DisplayName =
        "A queued D1 push that fails at the max attempt count is marked abandoned, logged as an error, and is never sent " +
        "again by the retry job.")]
    public async Task push_past_the_max_attempts_is_abandoned_logged_and_not_retried()
    {
        // Arrange
        var id = _fixture.CreateGuid().ToString();
        _store.Seed(new D1SearchPushRetry
        {
            DocumentId = id,
            Operation = nameof(D1SearchSyncOperation.Upsert),
            Attempts = D1SearchPushRetryPolicy.MaxAttempts - 1,
            Status = D1SearchPushRetryStatus.Pending,
            NextAttemptUtc = DateTime.UtcNow.AddMinutes(-1)
        });
        CatalogueHolds(id, Document(id));
        WriterFails();
        var service = RetryService();

        // Act
        await service.RetryDue(CancellationToken.None);
        var secondRun = await service.RetryDue(CancellationToken.None);

        // Assert
        var queued = _store.Single();
        queued.Status.Should().Be(D1SearchPushRetryStatus.Abandoned);
        queued.Attempts.Should().Be(D1SearchPushRetryPolicy.MaxAttempts);
        secondRun.Due.Should().Be(0);
        secondRun.Abandoned.Should().Be(1);
        _writer.Verify(w => w.Write(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()),
            Times.Once);
        _recorderLogger.Verify(l => l.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.IsAny<It.IsAnyType>(),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "A queued D1 push whose next attempt time has not passed is not sent by the retry job, so backoff is respected.")]
    public async Task push_that_is_not_yet_due_is_not_sent_by_the_retry_job()
    {
        // Arrange
        var id = _fixture.CreateGuid().ToString();
        _store.Seed(new D1SearchPushRetry
        {
            DocumentId = id,
            Operation = nameof(D1SearchSyncOperation.Upsert),
            Attempts = 1,
            Status = D1SearchPushRetryStatus.Pending,
            NextAttemptUtc = DateTime.UtcNow.AddHours(1)
        });
        WriterSucceeds();

        // Act
        var result = await RetryService().RetryDue(CancellationToken.None);

        // Assert
        result.Due.Should().Be(0);
        result.Pending.Should().Be(1);
        _writer.Verify(w => w.Write(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

}
