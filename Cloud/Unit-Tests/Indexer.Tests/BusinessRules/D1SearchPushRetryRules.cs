using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Search;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using Xunit;

namespace Indexer.Tests.BusinessRules;

/// <summary>
/// #1709: a D1 push that is not confirmed is queued durably, retried once it is due, cleared when a retry is confirmed
/// (or superseded), and abandoned and logged at the max attempts. Each subject is built by the AutoMocker; the
/// collaborators are mocks, and the time is fixed through a mocked <see cref="TimeProvider"/>.
/// </summary>
public class D1SearchPushRetryRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly DateTime _now = DateTime.UtcNow;

    public D1SearchPushRetryRules()
    {
        _mocker.GetMock<TimeProvider>()
            .Setup(t => t.GetUtcNow())
            .Returns(() => new DateTimeOffset(_now, TimeSpan.Zero));
        _mocker.Use<TimeSpan?>(null);
        _mocker.GetMock<ID1SearchIndexWriter>()
            .SetupGet(w => w.IsActive)
            .Returns(true);
        _mocker.GetMock<ID1SearchPushRetryStore>()
            .Setup(s => s.ListDueAsync(It.IsAny<DateTime>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<D1SearchPushRetry>());
        _mocker.GetMock<ID1SearchPushRetryStore>()
            .Setup(s => s.ListPendingFailedBeforeAsync(It.IsAny<DateTime>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<D1SearchPushRetry>());
        _mocker.GetMock<ID1SearchPushRetryStore>()
            .Setup(s => s.SaveAsync(It.IsAny<D1SearchPushRetry>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _mocker.GetMock<ID1SearchPushRetryStore>()
            .Setup(s => s.DeleteIfUnchangedAsync(It.IsAny<D1SearchPushRetry>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _mocker.GetMock<ID1SearchPushRetryStore>()
            .Setup(s => s.ListAbandonedFailedBeforeAsync(It.IsAny<DateTime>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<D1SearchPushRetry>());
    }

    private D1SearchDocument Document(string id) => new()
    {
        Id = id,
        Title = _fixture.CreateTitle(),
        Release = _fixture.Create<DateTimeOffset>(),
        Duration = _fixture.CreateDuration().ToString(@"hh\:mm\:ss"),
        ModifiedAt = _fixture.Create<long>()
    };

    private D1SearchPushRetry Queued(string id, D1SearchSyncOperation operation, int attempts, DateTime nextAttemptUtc) => new()
    {
        Id = D1SearchPushRetry.CreateId(operation.ToString(), id),
        DocumentId = id,
        Operation = operation.ToString(),
        Attempts = attempts,
        Status = D1SearchPushRetryStatus.Pending,
        NextAttemptUtc = nextAttemptUtc,
        FirstFailedUtc = nextAttemptUtc.AddHours(-1),
        LastFailedUtc = nextAttemptUtc.AddHours(-1)
    };

    private D1SearchPushRetry Abandoned(string id, DateTime lastFailedUtc) => new()
    {
        Id = D1SearchPushRetry.CreateId(nameof(D1SearchSyncOperation.Upsert), id),
        DocumentId = id,
        Operation = nameof(D1SearchSyncOperation.Upsert),
        Attempts = D1SearchPushRetryPolicy.MaxAttempts,
        Status = D1SearchPushRetryStatus.Abandoned,
        NextAttemptUtc = lastFailedUtc,
        FirstFailedUtc = lastFailedUtc.AddDays(-1),
        LastFailedUtc = lastFailedUtc
    };

    private void AbandonedHolds(params D1SearchPushRetry[] abandoned) =>
        _mocker.GetMock<ID1SearchPushRetryStore>()
            .Setup(s => s.ListAbandonedFailedBeforeAsync(It.IsAny<DateTime>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(abandoned.ToList());

    private void QueueHolds(params D1SearchPushRetry[] due) =>
        _mocker.GetMock<ID1SearchPushRetryStore>()
            .Setup(s => s.ListDueAsync(It.IsAny<DateTime>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(due.ToList());

    private void CatalogueHolds(params D1SearchCandidate[] candidates) =>
        _mocker.GetMock<ID1SearchCatalogue>()
            .Setup(c => c.ReadByIds(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .Returns(ToAsync(candidates));

    private static async IAsyncEnumerable<D1SearchCandidate> ToAsync(D1SearchCandidate[] candidates)
    {
        foreach (var candidate in candidates)
        {
            yield return candidate;
        }

        await Task.CompletedTask;
    }

    private void SyncConfirms() =>
        _mocker.GetMock<ID1SearchSyncClient>()
            .Setup(s => s.UpsertDocuments(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyCollection<D1SearchDocument> d, CancellationToken _) =>
                new D1SearchSyncResult(d.Count, 0, []));

    private void SyncDeleteConfirms() =>
        _mocker.GetMock<ID1SearchSyncClient>()
            .Setup(s => s.DeleteDocuments(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyCollection<string> ids, CancellationToken _) =>
                new D1SearchSyncResult(0, ids.Count, []));

    private void SyncUpsertFails(string id) =>
        _mocker.GetMock<ID1SearchSyncClient>()
            .Setup(s => s.UpsertDocuments(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new D1SearchSyncResult(0, 0,
                [new D1SearchSyncFailure(id, D1SearchSyncOperation.Upsert, 1, "HTTP 503", _now, "WriterFailed")]));

    private void SyncDeleteFails(string id) =>
        _mocker.GetMock<ID1SearchSyncClient>()
            .Setup(s => s.DeleteDocuments(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new D1SearchSyncResult(0, 0,
                [new D1SearchSyncFailure(id, D1SearchSyncOperation.Delete, 1, "HTTP 503", _now, "WriterFailed")]));

    private D1SearchPushRetryService Service() => _mocker.CreateInstance<D1SearchPushRetryService>();

    private D1SearchPushFailureRecorder Recorder() => _mocker.CreateInstance<D1SearchPushFailureRecorder>();

    private D1SearchSyncClient SyncClient() => _mocker.CreateInstance<D1SearchSyncClient>();

    [Fact(DisplayName =
        "A D1 push that is not confirmed is queued with its document id, operation, error class, attempt count and next " +
        "attempt time, so the retry job can find and re-send it.")]
    public async Task failed_push_is_queued_with_its_retry_details()
    {
        // Arrange
        var id = _fixture.CreateGuid().ToString();
        D1SearchPushRetry? saved = null;
        _mocker.GetMock<ID1SearchPushRetryStore>()
            .Setup(s => s.GetAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((D1SearchPushRetry?)null);
        _mocker.GetMock<ID1SearchPushRetryStore>()
            .Setup(s => s.SaveAsync(It.IsAny<D1SearchPushRetry>(), It.IsAny<CancellationToken>()))
            .Callback<D1SearchPushRetry, CancellationToken>((r, _) => saved = r)
            .ReturnsAsync(true);
        var failure = new D1SearchSyncFailure(id, D1SearchSyncOperation.Upsert, 1, "HTTP 503", _now, "WriterFailed");

        // Act
        await Recorder().RecordAsync([failure], CancellationToken.None);

        // Assert
        saved.Should().NotBeNull();
        saved!.DocumentId.Should().Be(id);
        saved.Operation.Should().Be(nameof(D1SearchSyncOperation.Upsert));
        saved.ErrorClass.Should().Be("WriterFailed");
        saved.Attempts.Should().Be(1);
        saved.Status.Should().Be(D1SearchPushRetryStatus.Pending);
        saved.NextAttemptUtc.Should().Be(_now + D1SearchPushRetryPolicy.DelayAfter(1));
    }

    [Fact(DisplayName =
        "A D1 push that fails again while queued adds its attempts to the queued count and pushes the next attempt back " +
        "from the time of that failure, so the document is not lost.")]
    public async Task push_that_fails_again_while_queued_is_pushed_back_from_its_new_failure()
    {
        // Arrange
        var id = _fixture.CreateGuid().ToString();
        var existing = Queued(id, D1SearchSyncOperation.Upsert, 2, _now.AddMinutes(-1));
        _mocker.GetMock<ID1SearchPushRetryStore>()
            .Setup(s => s.GetAsync(nameof(D1SearchSyncOperation.Upsert), id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(existing);
        var failure = new D1SearchSyncFailure(id, D1SearchSyncOperation.Upsert, 1, "HTTP 503", _now, "WriterFailed");

        // Act
        await Recorder().RecordAsync([failure], CancellationToken.None);

        // Assert
        existing.Attempts.Should().Be(3);
        existing.Status.Should().Be(D1SearchPushRetryStatus.Pending);
        existing.NextAttemptUtc.Should().Be(_now + D1SearchPushRetryPolicy.DelayAfter(3));
    }

    [Fact(DisplayName =
        "A queued D1 push that fails at the max attempt count is marked abandoned and logged once at Error, and the retry " +
        "job never sends it again.")]
    public async Task push_that_reaches_the_max_attempts_is_abandoned_and_logged_once_at_error()
    {
        // Arrange
        var id = _fixture.CreateGuid().ToString();
        var existing = Queued(id, D1SearchSyncOperation.Upsert, D1SearchPushRetryPolicy.MaxAttempts - 1, _now.AddMinutes(-1));
        _mocker.GetMock<ID1SearchPushRetryStore>()
            .Setup(s => s.GetAsync(nameof(D1SearchSyncOperation.Upsert), id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(existing);
        var failure = new D1SearchSyncFailure(id, D1SearchSyncOperation.Upsert, 1, "HTTP 503", _now, "WriterFailed");

        // Act
        await Recorder().RecordAsync([failure], CancellationToken.None);
        await Recorder().RecordAsync([failure], CancellationToken.None);

        // Assert
        existing.Status.Should().Be(D1SearchPushRetryStatus.Abandoned);
        existing.Attempts.Should().Be(D1SearchPushRetryPolicy.MaxAttempts + 1);
        _mocker.GetMock<ILogger<D1SearchPushFailureRecorder>>().Verify(l => l.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.IsAny<It.IsAnyType>(),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "A queued D1 push whose store write fails is logged at Error and does not throw, so a Cosmos problem never breaks " +
        "the write path that reported the failure.")]
    public async Task store_failure_while_queueing_is_logged_and_does_not_throw()
    {
        // Arrange
        var id = _fixture.CreateGuid().ToString();
        _mocker.GetMock<ID1SearchPushRetryStore>()
            .Setup(s => s.GetAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((D1SearchPushRetry?)null);
        _mocker.GetMock<ID1SearchPushRetryStore>()
            .Setup(s => s.SaveAsync(It.IsAny<D1SearchPushRetry>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("LookUps unavailable"));
        var failure = new D1SearchSyncFailure(id, D1SearchSyncOperation.Upsert, 1, "HTTP 503", _now, "WriterFailed");

        // Act
        var act = () => Recorder().RecordAsync([failure], CancellationToken.None);

        // Assert
        await act.Should().NotThrowAsync();
        _mocker.GetMock<ILogger<D1SearchPushFailureRecorder>>().Verify(l => l.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.IsAny<It.IsAnyType>(),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "The retry delay starts at five minutes, doubles after each further failed send, and is capped at six hours.")]
    public void retry_delay_starts_at_five_minutes_doubles_and_is_capped_at_six_hours()
    {
        // Arrange
        var first = TimeSpan.FromMinutes(5);

        // Act
        var afterFirstFailure = D1SearchPushRetryPolicy.DelayAfter(1);
        var afterSecondFailure = D1SearchPushRetryPolicy.DelayAfter(2);
        var afterLongRun = D1SearchPushRetryPolicy.DelayAfter(40);

        // Assert
        afterFirstFailure.Should().Be(first);
        afterSecondFailure.Should().Be(first * 2);
        afterLongRun.Should().Be(TimeSpan.FromHours(6));
    }

    [Fact(DisplayName =
        "The retry window runs from the first failure to the abandon: the waits sum to 22 hours 35 minutes, and the six-hour " +
        "cap is reached before the last of them.")]
    public void retry_window_is_the_sum_of_the_waits_and_reaches_the_cap()
    {
        // Arrange
        var expectedWindow = TimeSpan.FromMinutes(1355);

        // Act
        var window = D1SearchPushRetryPolicy.RetryWindow;
        var capReached = D1SearchPushRetryPolicy.DelayAfter(D1SearchPushRetryPolicy.MaxAttempts - 1);

        // Assert
        window.Should().Be(expectedWindow);
        capReached.Should().Be(TimeSpan.FromHours(6));
    }

    [Fact(DisplayName =
        "A D1 write whose batch is not confirmed is queued through the recorder with each document's id, operation and " +
        "error class, so a failed write-path push is not left out of search.")]
    public async Task unconfirmed_write_is_queued_with_its_id_operation_and_error_class()
    {
        // Arrange
        var id = _fixture.CreateGuid().ToString();
        _mocker.GetMock<ID1SearchIndexWriter>()
            .Setup(w => w.Write(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new D1SearchWriteResult(true, false, 0, 0, 0, 0, "HTTP 503"));

        // Act
        await SyncClient().UpsertDocuments([Document(id)], CancellationToken.None);

        // Assert
        _mocker.GetMock<ID1SearchPushFailureRecorder>().Verify(r => r.RecordAsync(
            It.Is<IReadOnlyCollection<D1SearchSyncFailure>>(f => f.Single().Id == id
                && f.Single().Operation == D1SearchSyncOperation.Upsert
                && f.Single().ErrorClass == "WriterFailed"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A D1 write that throws is queued with the exception type as its error class, so the failure can be told apart " +
        "from a refused write.")]
    public async Task write_that_throws_is_queued_with_the_exception_type_as_its_error_class()
    {
        // Arrange
        var id = _fixture.CreateGuid().ToString();
        _mocker.GetMock<ID1SearchIndexWriter>()
            .Setup(w => w.Write(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("socket reset"));

        // Act
        await SyncClient().UpsertDocuments([Document(id)], CancellationToken.None);

        // Assert
        _mocker.GetMock<ID1SearchPushFailureRecorder>().Verify(r => r.RecordAsync(
            It.Is<IReadOnlyCollection<D1SearchSyncFailure>>(f => f.Single().ErrorClass == nameof(InvalidOperationException)),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A queued D1 push that the retry job confirms is removed from the queue, so the document is not retried again.")]
    public async Task retry_that_is_confirmed_clears_the_queued_push()
    {
        // Arrange
        var id = _fixture.CreateGuid().ToString();
        QueueHolds(Queued(id, D1SearchSyncOperation.Upsert, 1, _now.AddMinutes(-1)));
        CatalogueHolds(new D1SearchCandidate(id, Document(id)));
        SyncConfirms();

        // Act
        var result = await Service().RetryDue(CancellationToken.None);

        // Assert
        result.Succeeded.Should().Be(1);
        _mocker.GetMock<ID1SearchPushRetryStore>().Verify(s => s.DeleteIfUnchangedAsync(
            It.Is<D1SearchPushRetry>(r => r.DocumentId == id && r.Operation == nameof(D1SearchSyncOperation.Upsert)),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A queued D1 push that is not confirmed again is left queued for the recorder to count, so it is not removed " +
        "before it has succeeded.")]
    public async Task retry_that_is_not_confirmed_leaves_the_queued_push_in_place()
    {
        // Arrange
        var id = _fixture.CreateGuid().ToString();
        QueueHolds(Queued(id, D1SearchSyncOperation.Upsert, 2, _now.AddMinutes(-1)));
        CatalogueHolds(new D1SearchCandidate(id, Document(id)));
        SyncUpsertFails(id);

        // Act
        var result = await Service().RetryDue(CancellationToken.None);

        // Assert
        result.Failed.Should().Be(1);
        _mocker.GetMock<ID1SearchPushRetryStore>().Verify(s => s.DeleteIfUnchangedAsync(
            It.IsAny<D1SearchPushRetry>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "A queued delete for a document that is eligible again is not sent as a delete: the current document is upserted " +
        "instead, so an eligible document is never removed from D1.")]
    public async Task stale_delete_for_an_eligible_document_upserts_the_current_document()
    {
        // Arrange
        var id = _fixture.CreateGuid().ToString();
        QueueHolds(Queued(id, D1SearchSyncOperation.Delete, 1, _now.AddMinutes(-1)));
        CatalogueHolds(new D1SearchCandidate(id, Document(id)));
        SyncConfirms();

        // Act
        await Service().RetryDue(CancellationToken.None);

        // Assert
        _mocker.GetMock<ID1SearchSyncClient>().Verify(s => s.UpsertDocuments(
            It.Is<IReadOnlyCollection<D1SearchDocument>>(d => d.Single().Id == id), It.IsAny<CancellationToken>()), Times.Once);
        _mocker.GetMock<ID1SearchSyncClient>().Verify(s => s.DeleteDocuments(
            It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "A queued delete for a document that is still excluded or gone is sent as a delete and cleared once confirmed.")]
    public async Task queued_delete_for_an_excluded_or_missing_document_is_sent_and_cleared()
    {
        // Arrange
        var id = _fixture.CreateGuid().ToString();
        QueueHolds(Queued(id, D1SearchSyncOperation.Delete, 1, _now.AddMinutes(-1)));
        CatalogueHolds([]);
        SyncDeleteConfirms();

        // Act
        var result = await Service().RetryDue(CancellationToken.None);

        // Assert
        result.Succeeded.Should().Be(1);
        _mocker.GetMock<ID1SearchSyncClient>().Verify(s => s.DeleteDocuments(
            It.Is<IReadOnlyCollection<string>>(ids => ids.Single() == id), It.IsAny<CancellationToken>()), Times.Once);
        _mocker.GetMock<ID1SearchPushRetryStore>().Verify(s => s.DeleteIfUnchangedAsync(
            It.Is<D1SearchPushRetry>(r => r.DocumentId == id && r.Operation == nameof(D1SearchSyncOperation.Delete)),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A queued delete that is not confirmed again is left queued, so the next attempt can still remove the document.")]
    public async Task unconfirmed_queued_delete_is_left_queued()
    {
        // Arrange
        var id = _fixture.CreateGuid().ToString();
        QueueHolds(Queued(id, D1SearchSyncOperation.Delete, 1, _now.AddMinutes(-1)));
        CatalogueHolds([]);
        SyncDeleteFails(id);

        // Act
        var result = await Service().RetryDue(CancellationToken.None);

        // Assert
        result.Failed.Should().Be(1);
        _mocker.GetMock<ID1SearchPushRetryStore>().Verify(s => s.DeleteIfUnchangedAsync(
            It.IsAny<D1SearchPushRetry>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "A queued D1 push whose document cannot be built is recorded as a failed attempt and stays queued, so it is retried " +
        "rather than dropped.")]
    public async Task push_whose_document_cannot_be_built_is_recorded_as_a_failed_attempt()
    {
        // Arrange
        var id = _fixture.CreateGuid().ToString();
        QueueHolds(Queued(id, D1SearchSyncOperation.Upsert, 1, _now.AddMinutes(-1)));
        CatalogueHolds(new D1SearchCandidate(id, null, BuildFailed: true));

        // Act
        var result = await Service().RetryDue(CancellationToken.None);

        // Assert
        result.Failed.Should().Be(1);
        _mocker.GetMock<ID1SearchPushFailureRecorder>().Verify(r => r.RecordAsync(
            It.Is<IReadOnlyCollection<D1SearchSyncFailure>>(f => f.Single().Id == id && f.Single().ErrorClass == "BuildFailed"),
            It.IsAny<CancellationToken>()), Times.Once);
        _mocker.GetMock<ID1SearchPushRetryStore>().Verify(s => s.DeleteIfUnchangedAsync(
            It.IsAny<D1SearchPushRetry>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "A queued D1 push superseded by a send for the same document is cleared, because the send decided from current state " +
        "owns the document now and is itself queued if it fails.")]
    public async Task superseded_queued_push_is_cleared_when_the_current_state_is_sent_instead()
    {
        // Arrange
        var id = _fixture.CreateGuid().ToString();
        QueueHolds(Queued(id, D1SearchSyncOperation.Upsert, 1, _now.AddMinutes(-1)));
        CatalogueHolds([]);
        SyncDeleteFails(id);

        // Act
        await Service().RetryDue(CancellationToken.None);

        // Assert
        _mocker.GetMock<ID1SearchPushRetryStore>().Verify(s => s.DeleteIfUnchangedAsync(
            It.Is<D1SearchPushRetry>(r => r.DocumentId == id && r.Operation == nameof(D1SearchSyncOperation.Upsert)),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "The retry job asks the queue for at most the per-run cap of due pushes, so one run cannot send an unbounded backlog.")]
    public async Task retry_run_asks_the_queue_for_no_more_than_the_per_run_cap()
    {
        // Arrange
        CatalogueHolds([]);

        // Act
        await Service().RetryDue(CancellationToken.None);

        // Assert
        _mocker.GetMock<ID1SearchPushRetryStore>().Verify(s => s.ListDueAsync(
            It.IsAny<DateTime>(),
            D1SearchPushRetryPolicy.MaxRetriesPerRun,
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "An abandoned D1 push-retry item is cleared once it is older than the 7-day retention, and a newer abandoned item is kept.")]
    public async Task abandoned_push_is_cleared_once_older_than_the_seven_day_retention_and_a_newer_one_is_kept()
    {
        // Arrange
        var expiredId = _fixture.CreateGuid().ToString();
        var newerId = _fixture.CreateGuid().ToString();
        AbandonedHolds(
            Abandoned(expiredId, _now - D1SearchPushRetryPolicy.AbandonedRetention - TimeSpan.FromMinutes(1)),
            Abandoned(newerId, _now - D1SearchPushRetryPolicy.AbandonedRetention + TimeSpan.FromHours(1)));

        // Act
        var result = await Service().RetryDue(CancellationToken.None);

        // Assert
        result.Cleared.Should().Be(1);
        _mocker.GetMock<ID1SearchPushRetryStore>().Verify(s => s.DeleteIfUnchangedAsync(
            It.Is<D1SearchPushRetry>(r => r.DocumentId == expiredId), It.IsAny<CancellationToken>()), Times.Once);
        _mocker.GetMock<ID1SearchPushRetryStore>().Verify(s => s.DeleteIfUnchangedAsync(
            It.Is<D1SearchPushRetry>(r => r.DocumentId == newerId), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "The abandoned-item clear reads at most one bounded page per run, with a cutoff seven days back, and never clears a " +
        "pending (active) push or an abandoned push inside the retention.")]
    public async Task abandoned_clear_is_bounded_and_never_touches_an_active_or_recent_push()
    {
        // Arrange
        var pendingId = _fixture.CreateGuid().ToString();
        var pending = Queued(pendingId, D1SearchSyncOperation.Upsert, 2, _now.AddMinutes(30));
        var recentId = _fixture.CreateGuid().ToString();
        AbandonedHolds(Abandoned(recentId, _now - TimeSpan.FromDays(1)), pending);

        // Act
        var result = await Service().RetryDue(CancellationToken.None);

        // Assert
        result.Cleared.Should().Be(0);
        _mocker.GetMock<ID1SearchPushRetryStore>().Verify(s => s.ListAbandonedFailedBeforeAsync(
            _now - D1SearchPushRetryPolicy.AbandonedRetention,
            D1SearchPushRetryPolicy.MaxAbandonedClearedPerRun,
            It.IsAny<CancellationToken>()), Times.Once);
        _mocker.GetMock<ID1SearchPushRetryStore>().Verify(s => s.DeleteIfUnchangedAsync(
            It.IsAny<D1SearchPushRetry>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "A failed delete of one expired abandoned D1 push-retry item is logged as a Warning, and the next expired item on the " +
        "same page is still cleared.")]
    public async Task failed_delete_of_one_expired_abandoned_push_is_logged_and_the_next_one_is_still_cleared()
    {
        // Arrange
        var failingId = _fixture.CreateGuid().ToString();
        var clearedId = _fixture.CreateGuid().ToString();
        AbandonedHolds(
            Abandoned(failingId, _now - D1SearchPushRetryPolicy.AbandonedRetention - TimeSpan.FromHours(2)),
            Abandoned(clearedId, _now - D1SearchPushRetryPolicy.AbandonedRetention - TimeSpan.FromHours(1)));
        _mocker.GetMock<ID1SearchPushRetryStore>()
            .Setup(s => s.DeleteIfUnchangedAsync(It.Is<D1SearchPushRetry>(r => r.DocumentId == failingId), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("HTTP 503"));

        // Act
        var result = await Service().RetryDue(CancellationToken.None);

        // Assert
        result.Cleared.Should().Be(1);
        _mocker.GetMock<ID1SearchPushRetryStore>().Verify(s => s.DeleteIfUnchangedAsync(
            It.Is<D1SearchPushRetry>(r => r.DocumentId == clearedId), It.IsAny<CancellationToken>()), Times.Once);
        _mocker.GetMock<ILogger<D1SearchPushRetryService>>().Verify(l => l.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.IsAny<It.IsAnyType>(),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "A pending D1 push whose first failure is older than the retry window is reported as stale, so a retry job that is " +
        "not keeping up is visible.")]
    public async Task pending_push_older_than_the_retry_window_is_reported_as_stale()
    {
        // Arrange
        var stale = Queued(_fixture.CreateGuid().ToString(), D1SearchSyncOperation.Upsert, 1, _now);
        _mocker.GetMock<ID1SearchPushRetryStore>()
            .Setup(s => s.ListPendingFailedBeforeAsync(It.IsAny<DateTime>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<D1SearchPushRetry> { stale });

        // Act
        var result = await Service().RetryDue(CancellationToken.None);

        // Assert
        result.Stale.Should().Be(1);
        _mocker.GetMock<ID1SearchPushRetryStore>().Verify(s => s.ListPendingFailedBeforeAsync(
            _now - D1SearchPushRetryPolicy.RetryWindow,
            It.IsAny<int>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A confirmed retry clears a queued push that nobody else touched, using the ETag it was read with, so the queue " +
        "item is removed once the document is confirmed.")]
    public async Task confirmed_retry_clears_an_unchanged_queued_push_under_the_etag_it_was_read_with()
    {
        // Arrange
        var id = _fixture.CreateGuid().ToString();
        var listed = Queued(id, D1SearchSyncOperation.Upsert, 1, _now.AddMinutes(-1));
        listed.ETag = _fixture.Create<string>();
        QueueHolds(listed);
        CatalogueHolds(new D1SearchCandidate(id, Document(id)));
        SyncConfirms();

        // Act
        var result = await Service().RetryDue(CancellationToken.None);

        // Assert
        result.Succeeded.Should().Be(1);
        _mocker.GetMock<ID1SearchPushRetryStore>().Verify(s => s.DeleteIfUnchangedAsync(
            It.Is<D1SearchPushRetry>(r => r.DocumentId == id && r.ETag == listed.ETag),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A confirmed retry does not remove a queued push that a later failure re-queued with a new ETag, so the new failure " +
        "stays queued for the next retry run.")]
    public async Task confirmed_retry_does_not_remove_a_push_requeued_with_a_new_etag()
    {
        // Arrange
        var id = _fixture.CreateGuid().ToString();
        var listed = Queued(id, D1SearchSyncOperation.Upsert, 1, _now.AddMinutes(-1));
        listed.ETag = _fixture.Create<string>();
        QueueHolds(listed);
        CatalogueHolds(new D1SearchCandidate(id, Document(id)));
        SyncConfirms();
        // The store refuses the delete: the item was re-queued by a failure after this run read it, so it has a new ETag.
        _mocker.GetMock<ID1SearchPushRetryStore>()
            .Setup(s => s.DeleteIfUnchangedAsync(It.Is<D1SearchPushRetry>(r => r.ETag == listed.ETag), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        // Act
        var result = await Service().RetryDue(CancellationToken.None);

        // Assert
        result.Succeeded.Should().Be(0);
        _mocker.GetMock<ID1SearchPushRetryStore>().Verify(s => s.DeleteIfUnchangedAsync(
            It.Is<D1SearchPushRetry>(r => r.DocumentId == id && r.ETag == listed.ETag),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A queue update that hits an ETag conflict is retried against the item's current state, so the new failure is " +
        "counted on top of the other writer's attempts and is not lost.")]
    public async Task queue_update_that_hits_an_etag_conflict_is_retried_against_the_current_item()
    {
        // Arrange
        var id = _fixture.CreateGuid().ToString();
        var stale = Queued(id, D1SearchSyncOperation.Upsert, 2, _now.AddMinutes(-1));
        stale.ETag = _fixture.Create<string>();
        var current = Queued(id, D1SearchSyncOperation.Upsert, 3, _now.AddMinutes(-1));
        current.ETag = _fixture.Create<string>();
        var reads = 0;
        _mocker.GetMock<ID1SearchPushRetryStore>()
            .Setup(s => s.GetAsync(nameof(D1SearchSyncOperation.Upsert), id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => reads++ == 0 ? stale : current);
        _mocker.GetMock<ID1SearchPushRetryStore>()
            .SetupSequence(s => s.SaveAsync(It.IsAny<D1SearchPushRetry>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false)
            .ReturnsAsync(true);
        var failure = new D1SearchSyncFailure(id, D1SearchSyncOperation.Upsert, 1, "HTTP 503", _now, "WriterFailed");

        // Act
        await Recorder().RecordAsync([failure], CancellationToken.None);

        // Assert
        current.Attempts.Should().Be(4);
        _mocker.GetMock<ID1SearchPushRetryStore>().Verify(s => s.SaveAsync(
            It.Is<D1SearchPushRetry>(r => r.ETag == current.ETag && r.Attempts == 4),
            It.IsAny<CancellationToken>()), Times.Once);
        _mocker.GetMock<ILogger<D1SearchPushFailureRecorder>>().Verify(l => l.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.IsAny<It.IsAnyType>(),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "A queue update that keeps hitting an ETag conflict is logged at Warning after its bounded retries and does not throw, " +
        "so a lost attempt is reported rather than silently dropped.")]
    public async Task queue_update_that_keeps_conflicting_is_logged_at_warning_after_the_bounded_retries()
    {
        // Arrange
        var id = _fixture.CreateGuid().ToString();
        _mocker.GetMock<ID1SearchPushRetryStore>()
            .Setup(s => s.GetAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                var item = Queued(id, D1SearchSyncOperation.Upsert, 1, _now.AddMinutes(-1));
                item.ETag = _fixture.Create<string>();
                return item;
            });
        _mocker.GetMock<ID1SearchPushRetryStore>()
            .Setup(s => s.SaveAsync(It.IsAny<D1SearchPushRetry>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        var failure = new D1SearchSyncFailure(id, D1SearchSyncOperation.Upsert, 1, "HTTP 503", _now, "WriterFailed");

        // Act
        var act = () => Recorder().RecordAsync([failure], CancellationToken.None);

        // Assert
        await act.Should().NotThrowAsync();
        _mocker.GetMock<ID1SearchPushRetryStore>().Verify(s => s.SaveAsync(
            It.IsAny<D1SearchPushRetry>(), It.IsAny<CancellationToken>()),
            Times.Exactly(D1SearchPushFailureRecorder.MaxWriteAttempts));
        _mocker.GetMock<ILogger<D1SearchPushFailureRecorder>>().Verify(l => l.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.IsAny<It.IsAnyType>(),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "When most sends in a chunk fail, the retry run stops after that chunk: it sends no further chunk and leaves the " +
        "rest queued with their attempt counts unchanged (#1716).")]
    public async Task writer_that_fails_most_of_a_chunk_stops_the_run_and_leaves_the_rest_queued()
    {
        // Arrange
        var due = Enumerable.Range(0, 120).Select(_ => _fixture.CreateGuid().ToString()).ToArray();
        QueueHolds(due.Select(id => Queued(id, D1SearchSyncOperation.Upsert, 2, _now.AddMinutes(-1))).ToArray());
        CatalogueHolds(due.Select(id => new D1SearchCandidate(id, Document(id))).ToArray());
        _mocker.GetMock<ID1SearchSyncClient>()
            .Setup(s => s.UpsertDocuments(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyCollection<D1SearchDocument> docs, CancellationToken _) =>
                new D1SearchSyncResult(0, 0, docs.Select(d =>
                    new D1SearchSyncFailure(d.Id, D1SearchSyncOperation.Upsert, 1, "HTTP 503", _now, "WriterFailed")).ToList()));

        // Act
        var result = await Service().RetryDue(CancellationToken.None);

        // Assert
        result.Due.Should().Be(120);
        result.Failed.Should().Be(D1SearchPushRetryPolicy.SendChunkSize);
        _mocker.GetMock<ID1SearchSyncClient>().Verify(s => s.UpsertDocuments(
            It.Is<IReadOnlyCollection<D1SearchDocument>>(c => c.Count == D1SearchPushRetryPolicy.SendChunkSize),
            It.IsAny<CancellationToken>()), Times.Once);
        _mocker.GetMock<ID1SearchSyncClient>().Verify(s => s.UpsertDocuments(
            It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<CancellationToken>()), Times.Once);
        _mocker.GetMock<ID1SearchPushRetryStore>().Verify(s => s.DeleteIfUnchangedAsync(
            It.IsAny<D1SearchPushRetry>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "A retry run whose sends are confirmed sends every chunk of the due pushes, so a healthy writer is never cut short.")]
    public async Task healthy_writer_sends_every_chunk_of_the_due_pushes()
    {
        // Arrange
        var due = Enumerable.Range(0, 120).Select(_ => _fixture.CreateGuid().ToString()).ToArray();
        QueueHolds(due.Select(id => Queued(id, D1SearchSyncOperation.Upsert, 2, _now.AddMinutes(-1))).ToArray());
        CatalogueHolds(due.Select(id => new D1SearchCandidate(id, Document(id))).ToArray());
        SyncConfirms();

        // Act
        var result = await Service().RetryDue(CancellationToken.None);

        // Assert
        result.Failed.Should().Be(0);
        result.Succeeded.Should().Be(120);
        _mocker.GetMock<ID1SearchSyncClient>().Verify(s => s.UpsertDocuments(
            It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<CancellationToken>()), Times.Exactly(3));
    }
}
