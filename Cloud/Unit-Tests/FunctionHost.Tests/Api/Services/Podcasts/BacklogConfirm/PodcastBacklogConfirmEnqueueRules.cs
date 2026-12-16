using Api.Models;
using Api.Services.Podcasts;
using FluentAssertions;
using RedditPodcastPoster.Indexing.Models;
using RedditPodcastPoster.Models.Catalogue;
using Xunit;

namespace FunctionHost.Tests.Api.Services.Podcasts.BacklogConfirm;

/// <summary>
/// #1668: backlog confirm only ACCEPTS (HTTP 202) and leaves the work to a durable job. These rules pin the command side:
/// the lifecycle starts at Queued, one job per podcast, the preview hand-off keeps its 409 previewExpired meaning, and a
/// retry of the same preview resumes instead of starting over.
/// </summary>
public class PodcastBacklogConfirmEnqueueRules
{
    private readonly BacklogConfirmHarness _h = new();

    [Fact(DisplayName =
        "Accepting a backlog confirm saves a Queued job under the podcast's deterministic job id and queues one worker " +
        "message, and runs no index, because the HTTP request must return 202 before the slow enrichment starts.")]
    public async Task accepting_saves_a_queued_job_and_sends_one_message_without_indexing()
    {
        // Arrange
        await _h.Preview(_h.NewEpisodes(300));

        // Act
        var result = await _h.Confirm(requirePreview: true);

        // Assert
        result.Status.Should().Be(PodcastBacklogConfirmEnqueueStatus.Queued);
        result.JobId.Should().Be(BacklogConfirmJob.IdFor(_h.PodcastId));
        result.EnqueuedUtc.Should().Be(_h.Now);
        var job = (await _h.Jobs.Get(_h.PodcastId))!;
        job.Phase.Should().Be(BacklogConfirmJobPhase.Queued);
        job.EnqueuedUtc.Should().Be(_h.Now);
        job.TotalEpisodes.Should().Be(300);
        job.ProcessedEpisodes.Should().Be(0);
        _h.Queue.Messages.Should().ContainSingle().Which.PodcastId.Should().Be(_h.PodcastId);
        _h.Indexer.Batches.Should().BeEmpty("accepting must not index anything");
    }

    [Fact(DisplayName =
        "A confirm of a preview with no live hand-off is refused as PreviewExpired before any job or message exists, " +
        "because the 409 previewExpired contract is answered synchronously and never falls back to a slow walk.")]
    public async Task confirm_of_expired_preview_is_refused_synchronously()
    {
        // Arrange
        await _h.Preview(_h.NewEpisodes(10));
        _h.Time.Advance(TimeSpan.FromMinutes(11));

        // Act
        var result = await _h.Confirm(requirePreview: true);

        // Assert
        result.Status.Should().Be(PodcastBacklogConfirmEnqueueStatus.PreviewExpired);
        (await _h.Jobs.Get(_h.PodcastId)).Should().BeNull();
        _h.Queue.Messages.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Accepting a confirm of a preview keeps that preview's hand-off alive well past its 10-minute life and records " +
        "which attempt the job works through, because a job of hundreds of episodes outlasts the preview.")]
    public async Task accepting_retains_the_handoff_for_the_job()
    {
        // Arrange
        await _h.Preview(_h.NewEpisodes(20));
        var attempt = (await _h.Handoffs.Peek(_h.PodcastId, _h.Now))!.AttemptId;

        // Act
        await _h.Confirm(requirePreview: true);
        _h.Time.Advance(TimeSpan.FromMinutes(30));

        // Assert
        (await _h.Handoffs.Peek(_h.PodcastId, _h.Now)).Should().NotBeNull("the job retains its hand-off");
        (await _h.Jobs.Get(_h.PodcastId))!.PreviewAttemptId.Should().Be(attempt);
    }

    [Fact(DisplayName =
        "A direct confirm (no preview required) with no hand-off is still accepted and queued, because it discovers " +
        "inside the job rather than inside the request.")]
    public async Task direct_confirm_without_handoff_is_accepted()
    {
        // Act
        var result = await _h.Confirm(requirePreview: false);

        // Assert
        result.Status.Should().Be(PodcastBacklogConfirmEnqueueStatus.Queued);
        var job = (await _h.Jobs.Get(_h.PodcastId))!;
        job.PreviewAttemptId.Should().BeNull();
        job.RequirePreview.Should().BeFalse();
    }

    [Theory(DisplayName =
        "A second confirm while a fresh Queued or Running job holds the podcast is refused as AlreadyRunning and sends " +
        "no message, because a podcast has one backlog job at a time (single-flight).")]
    [InlineData(BacklogConfirmJobPhase.Queued)]
    [InlineData(BacklogConfirmJobPhase.Running)]
    public async Task a_fresh_job_makes_a_second_confirm_already_running(BacklogConfirmJobPhase phase)
    {
        // Arrange
        await _h.Preview(_h.NewEpisodes(10));
        await _h.Confirm(requirePreview: true);
        var job = (await _h.Jobs.Get(_h.PodcastId))!;
        job.Phase = phase;
        job.LastProgressUtc = _h.Now;
        await _h.Jobs.Save(job);
        _h.Time.Advance(BacklogConfirmJobRules.StaleAfter - TimeSpan.FromSeconds(1));

        // Act
        var result = await _h.Confirm(requirePreview: true);

        // Assert
        result.Status.Should().Be(PodcastBacklogConfirmEnqueueStatus.AlreadyRunning);
        _h.Queue.Messages.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "A job that stopped writing for the stale window no longer holds the podcast, and a confirm of the same preview " +
        "resumes at the offset it persisted, because retries must converge without redoing saved episodes.")]
    public async Task a_stale_job_of_the_same_preview_is_resumed_from_its_offset()
    {
        // Arrange
        await _h.Preview(_h.NewEpisodes(200));
        await _h.Confirm(requirePreview: true);
        var job = (await _h.Jobs.Get(_h.PodcastId))!;
        job.Phase = BacklogConfirmJobPhase.Running;
        job.ProcessedEpisodes = 100;
        job.BatchSize = 25;
        job.LastProgressUtc = _h.Now;
        await _h.Jobs.Save(job);
        _h.Time.Advance(BacklogConfirmJobRules.StaleAfter + TimeSpan.FromSeconds(1));

        // Act
        var result = await _h.Confirm(requirePreview: true);

        // Assert
        result.Status.Should().Be(PodcastBacklogConfirmEnqueueStatus.Queued);
        result.ResumedFromEpisode.Should().Be(100);
        var resumed = (await _h.Jobs.Get(_h.PodcastId))!;
        resumed.Phase.Should().Be(BacklogConfirmJobPhase.Queued);
        resumed.ProcessedEpisodes.Should().Be(100);
        resumed.BatchSize.Should().Be(25, "the size that fitted the budget is kept");
        _h.Queue.Messages.Should().HaveCount(2);
    }

    [Fact(DisplayName =
        "A Failed job of an earlier preview does not donate its offset to a confirm of a newer preview, because the " +
        "offset indexes into the earlier episode set only.")]
    public async Task a_failed_job_of_another_preview_starts_again_from_zero()
    {
        // Arrange
        await _h.Preview(_h.NewEpisodes(200));
        await _h.Confirm(requirePreview: true);
        var job = (await _h.Jobs.Get(_h.PodcastId))!;
        job.Phase = BacklogConfirmJobPhase.Failed;
        job.ProcessedEpisodes = 100;
        await _h.Jobs.Save(job);
        await _h.Preview(_h.NewEpisodes(150));

        // Act
        var result = await _h.Confirm(requirePreview: true);

        // Assert
        result.Status.Should().Be(PodcastBacklogConfirmEnqueueStatus.Queued);
        result.ResumedFromEpisode.Should().Be(0);
        (await _h.Jobs.Get(_h.PodcastId))!.TotalEpisodes.Should().Be(150);
    }

    [Fact(DisplayName =
        "A podcast name that resolves to nothing is NotFound and one that cannot be auto-indexed is NotPerformed, with " +
        "nothing saved or queued, because the 404 and 400 answers of the old synchronous confirm are unchanged.")]
    public async Task unresolvable_names_are_refused_with_the_old_statuses()
    {
        // Arrange
        _h.Mocker.Use<RedditPodcastPoster.Indexing.Services.IIndexer>(new ScriptedResolver(IndexStatus.NotFound));
        var notFound = await _h.Enqueuer.EnqueueAsync(new PodcastBacklogIndexRequest(_h.PodcastName), CancellationToken.None);
        _h.Mocker.Use<RedditPodcastPoster.Indexing.Services.IIndexer>(new ScriptedResolver(IndexStatus.NotPerformed));
        var notPerformed = await _h.Enqueuer.EnqueueAsync(new PodcastBacklogIndexRequest(_h.PodcastName), CancellationToken.None);

        // Assert
        notFound.Status.Should().Be(PodcastBacklogConfirmEnqueueStatus.NotFound);
        notPerformed.Status.Should().Be(PodcastBacklogConfirmEnqueueStatus.NotPerformed);
        _h.Jobs.Saves.Should().Be(0);
        _h.Queue.Messages.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When the queue send fails after the Queued job was saved, the job is compensated to Failed and the confirm " +
        "answers Failed, because a Queued job with no message would otherwise block the podcast until it went stale.")]
    public async Task queue_failure_compensates_the_job_to_failed()
    {
        // Arrange
        await _h.Preview(_h.NewEpisodes(10));
        _h.Queue.Fail = true;

        // Act
        var result = await _h.Confirm(requirePreview: true);

        // Assert
        result.Status.Should().Be(PodcastBacklogConfirmEnqueueStatus.Failed);
        (await _h.Jobs.Get(_h.PodcastId))!.Phase.Should().Be(BacklogConfirmJobPhase.Failed);
    }

    [Fact(DisplayName =
        "A job document expires on its own 7-day ttl: once expired the podcast has no job, and a confirm is accepted " +
        "as if none ever ran, because the container is operational status, not a lookup.")]
    public async Task an_expired_job_is_no_job()
    {
        // Arrange
        await _h.Preview(_h.NewEpisodes(10));
        await _h.Confirm(requirePreview: true);
        _h.Jobs.Expire(_h.PodcastId);
        await _h.Preview(_h.NewEpisodes(10));

        // Act
        var result = await _h.Confirm(requirePreview: true);

        // Assert
        result.Status.Should().Be(PodcastBacklogConfirmEnqueueStatus.Queued);
        (await _h.Jobs.Get(_h.PodcastId))!.TimeToLiveSeconds.Should().Be(7 * 24 * 60 * 60);
    }

    private sealed class ScriptedResolver(IndexStatus failure) : RedditPodcastPoster.Indexing.Services.IIndexer
    {
        public Task<IndexTargetResolution> ResolveTarget(string podcastName) =>
            Task.FromResult(new IndexTargetResolution(failure));

        public Task<IndexResponse> Index(Guid podcastId,
            RedditPodcastPoster.PodcastServices.Abstractions.Models.IndexingContext indexingContext,
            bool forceIndex = false) => throw new NotSupportedException();

        public Task<IndexResponse> Index(string podcastName,
            RedditPodcastPoster.PodcastServices.Abstractions.Models.IndexingContext indexingContext) =>
            throw new NotSupportedException();

        public Task<IndexPreviewResponse> Preview(string podcastName,
            RedditPodcastPoster.PodcastServices.Abstractions.Models.IndexingContext indexingContext) =>
            throw new NotSupportedException();
    }
}
