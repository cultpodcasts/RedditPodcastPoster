using FluentAssertions;
using Moq;
using Moq.AutoMock;
using Api.Models;
using Api.Services.Podcasts;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using Xunit;

namespace FunctionHost.Tests.Api.Services.Podcasts;

public class PodcastKindTransferJobUpdaterRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<ParentKindTransferJob> _savedJobs = [];
    private ParentKindTransferJob? _existingJob;
    private DateTime _now;

    public PodcastKindTransferJobUpdaterRules()
    {
        _now = _fixture.Create<DateTime>().ToUniversalTime();
        _mocker.GetMock<TimeProvider>()
            .Setup(t => t.GetUtcNow())
            .Returns(() => new DateTimeOffset(_now, TimeSpan.Zero));
        _mocker.GetMock<IParentKindTransferJobStore>()
            .Setup(s => s.Get(It.IsAny<Guid>()))
            .ReturnsAsync(() => _existingJob);
        _mocker.GetMock<IParentKindTransferJobStore>()
            .Setup(s => s.Save(It.IsAny<ParentKindTransferJob>()))
            .Callback<ParentKindTransferJob>(j => _savedJobs.Add(j))
            .Returns(Task.CompletedTask);
    }

    [Fact(DisplayName =
        "ApplyResult Accepted writes a Completed job with CompletedUtc, so GET can report the transfer finished.")]
    public async Task accepted_maps_to_completed()
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();
        var enqueuedUtc = _now.AddMinutes(-5);
        var playableCount = _fixture.Create<int>();
        var sut = _mocker.CreateInstance<PodcastKindTransferJobUpdater>();

        // Act
        await sut.ApplyResultAsync(
            new PodcastKindTransferResult(
                PodcastKindTransferStatus.Accepted, podcastId, CatalogueParentKind.TvShow, playableCount),
            enqueuedUtc);

        // Assert
        _savedJobs.Should().ContainSingle(j =>
            j.PodcastId == podcastId &&
            j.Phase == ParentKindTransferJobPhase.Completed &&
            j.CompletedUtc == _now &&
            j.PlayableCount == playableCount);
    }

    [Fact(DisplayName =
        "ApplyResult AlreadyRunning is a no-op when the stored job is already Completed, so a late duplicate " +
        "worker that lost the lock cannot clobber a finished transfer into eternal Running.")]
    public async Task already_running_leaves_completed_job_untouched()
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();
        var completedUtc = _now.AddMinutes(-2);
        _existingJob = new ParentKindTransferJob
        {
            PodcastId = podcastId,
            TargetKind = CatalogueParentKind.NewsOrganisation,
            Phase = ParentKindTransferJobPhase.Completed,
            EnqueuedUtc = _now.AddMinutes(-10),
            StartedUtc = _now.AddMinutes(-8),
            CompletedUtc = completedUtc,
            PlayableCount = _fixture.Create<int>()
        };
        var sut = _mocker.CreateInstance<PodcastKindTransferJobUpdater>();

        // Act
        await sut.ApplyResultAsync(
            new PodcastKindTransferResult(
                PodcastKindTransferStatus.AlreadyRunning, podcastId, CatalogueParentKind.NewsOrganisation),
            _existingJob.EnqueuedUtc);

        // Assert
        _savedJobs.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "ApplyResult AlreadyRunning does not write a Running job with CompletedUtc, even when no terminal job " +
        "exists yet, because that combination left GET stuck on Running forever.")]
    public async Task already_running_never_saves_running_with_completed_utc()
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();
        _existingJob = new ParentKindTransferJob
        {
            PodcastId = podcastId,
            TargetKind = CatalogueParentKind.TvShow,
            Phase = ParentKindTransferJobPhase.Queued,
            EnqueuedUtc = _now.AddMinutes(-1)
        };
        var sut = _mocker.CreateInstance<PodcastKindTransferJobUpdater>();

        // Act
        await sut.ApplyResultAsync(
            new PodcastKindTransferResult(
                PodcastKindTransferStatus.AlreadyRunning, podcastId, CatalogueParentKind.TvShow),
            _existingJob.EnqueuedUtc);

        // Assert
        _savedJobs.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "ApplyResult Failed writes a Failed job with a failure reason.")]
    public async Task failed_maps_to_failed_phase()
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();
        var sut = _mocker.CreateInstance<PodcastKindTransferJobUpdater>();

        // Act
        await sut.ApplyResultAsync(
            new PodcastKindTransferResult(
                PodcastKindTransferStatus.Failed, podcastId, CatalogueParentKind.TvShow),
            _now);

        // Assert
        _savedJobs.Should().ContainSingle(j =>
            j.Phase == ParentKindTransferJobPhase.Failed &&
            j.FailureReason != null &&
            j.CompletedUtc == _now);
    }

    [Fact(DisplayName =
        "A late completion whose job document has expired (absent) writes a fresh Completed job that takes its " +
        "enqueue time from the queue message and carries the default ttl, instead of throwing or dropping the " +
        "result, because Save upserts.")]
    public async Task late_completion_with_no_existing_job_writes_fresh_job()
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();
        var enqueuedUtc = _now.AddHours(-2);
        var playableCount = _fixture.Create<int>();
        _existingJob = null;
        var sut = _mocker.CreateInstance<PodcastKindTransferJobUpdater>();

        // Act
        await sut.ApplyResultAsync(
            new PodcastKindTransferResult(
                PodcastKindTransferStatus.Accepted, podcastId, CatalogueParentKind.NewsOrganisation, playableCount),
            enqueuedUtc);

        // Assert
        _savedJobs.Should().ContainSingle(j =>
            j.PodcastId == podcastId &&
            j.TargetKind == CatalogueParentKind.NewsOrganisation &&
            j.Phase == ParentKindTransferJobPhase.Completed &&
            j.EnqueuedUtc == enqueuedUtc &&
            j.StartedUtc == _now &&
            j.CompletedUtc == _now &&
            j.PlayableCount == playableCount &&
            j.TimeToLiveSeconds == ParentKindTransferJob.DefaultTimeToLiveSeconds);
    }

    [Fact(DisplayName =
        "A late completion over an existing Running job keeps that job's enqueue and start times, because the " +
        "job still exists and its history is authoritative.")]
    public async Task completion_over_existing_job_keeps_enqueue_and_start_times()
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();
        _existingJob = new ParentKindTransferJob
        {
            PodcastId = podcastId,
            TargetKind = CatalogueParentKind.TvShow,
            Phase = ParentKindTransferJobPhase.Running,
            EnqueuedUtc = _now.AddMinutes(-10),
            StartedUtc = _now.AddMinutes(-8)
        };
        var sut = _mocker.CreateInstance<PodcastKindTransferJobUpdater>();

        // Act
        await sut.ApplyResultAsync(
            new PodcastKindTransferResult(
                PodcastKindTransferStatus.Accepted, podcastId, CatalogueParentKind.TvShow),
            _now.AddMinutes(-9));

        // Assert
        _savedJobs.Should().ContainSingle(j =>
            j.Phase == ParentKindTransferJobPhase.Completed &&
            j.EnqueuedUtc == _existingJob.EnqueuedUtc &&
            j.StartedUtc == _existingJob.StartedUtc);
    }

    [Fact(DisplayName =
        "ApplyResult AlreadyRunning with no existing job writes nothing, because a worker that lost the lock must " +
        "not fabricate a job for a transfer someone else owns.")]
    public async Task already_running_with_no_existing_job_writes_nothing()
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();
        _existingJob = null;
        var sut = _mocker.CreateInstance<PodcastKindTransferJobUpdater>();

        // Act
        await sut.ApplyResultAsync(
            new PodcastKindTransferResult(
                PodcastKindTransferStatus.AlreadyRunning, podcastId, CatalogueParentKind.TvShow),
            _now);

        // Assert
        _savedJobs.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "MarkRunning on an expired (absent) job writes a Running job with the queue message's enqueue time, the " +
        "start time and the default ttl, without needing an existing job.")]
    public async Task mark_running_on_expired_job_writes_running()
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();
        var enqueuedUtc = _now.AddHours(-3);
        _existingJob = null;
        var sut = _mocker.CreateInstance<PodcastKindTransferJobUpdater>();

        // Act
        await sut.MarkRunningAsync(podcastId, CatalogueParentKind.NewsOrganisation, enqueuedUtc);

        // Assert
        _savedJobs.Should().ContainSingle(j =>
            j.PodcastId == podcastId &&
            j.TargetKind == CatalogueParentKind.NewsOrganisation &&
            j.Phase == ParentKindTransferJobPhase.Running &&
            j.EnqueuedUtc == enqueuedUtc &&
            j.StartedUtc == _now &&
            j.CompletedUtc == null &&
            j.TimeToLiveSeconds == ParentKindTransferJob.DefaultTimeToLiveSeconds);
    }

    [Theory(DisplayName =
        "A redirect refusal of a kind transfer (Conflict or ServiceUnavailable carrying a message) writes a Failed job whose failure reason is that message, so the curator sees why (#1787); a Conflict with no message keeps the generic reason.")]
    [InlineData(PodcastKindTransferStatus.Conflict, true)]
    [InlineData(PodcastKindTransferStatus.ServiceUnavailable, true)]
    [InlineData(PodcastKindTransferStatus.Conflict, false)]
    public async Task refusal_with_a_message_is_the_failure_reason(PodcastKindTransferStatus status, bool hasMessage)
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();
        var message = _fixture.Create<string>();
        var sut = _mocker.CreateInstance<PodcastKindTransferJobUpdater>();

        // Act
        await sut.ApplyResultAsync(
            new PodcastKindTransferResult(
                status, podcastId, CatalogueParentKind.NewsOrganisation, Error: hasMessage ? message : null),
            _now.AddMinutes(-1));

        // Assert
        var job = _savedJobs.Should().ContainSingle().Subject;
        job.Phase.Should().Be(ParentKindTransferJobPhase.Failed);
        job.FailureReason.Should().Be(hasMessage ? message : "Transfer conflict.");
    }
}
