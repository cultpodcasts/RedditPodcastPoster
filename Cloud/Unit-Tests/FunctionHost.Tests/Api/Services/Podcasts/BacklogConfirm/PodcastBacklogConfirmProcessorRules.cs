using Api.Models;
using Api.Services.Podcasts;
using FluentAssertions;
using Moq;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Indexing.Models;
using RedditPodcastPoster.Models.Catalogue;
using Xunit;

namespace FunctionHost.Tests.Api.Services.Podcasts.BacklogConfirm;

/// <summary>
/// #1668: the worker turns the preview's episodes into saved, enriched episodes batch by batch, persisting its offset
/// after every batch, so a cold start of hundreds of episodes can neither lose all progress to a timeout nor leave a
/// saved episode unenriched, and a retry converges without duplicates.
/// </summary>
public class PodcastBacklogConfirmProcessorRules
{
    private readonly BacklogConfirmHarness _h = new();

    private async Task<PodcastBacklogConfirmQueueMessage> Accept(int episodes, bool requirePreview = true)
    {
        if (episodes > 0)
        {
            await _h.Preview(_h.NewEpisodes(episodes));
        }

        (await _h.Confirm(requirePreview)).Status.Should().Be(PodcastBacklogConfirmEnqueueStatus.Queued);
        return _h.LastMessage;
    }

    [Fact(DisplayName =
        "A job runs Queued -> Running -> Completed: it stamps start, heartbeat and completion in UTC, reports every " +
        "episode processed, and drops the preview hand-off it finished with.")]
    public async Task job_lifecycle_accepted_running_completed()
    {
        // Arrange
        var message = await Accept(120);
        var phases = new List<BacklogConfirmJobPhase>();
        _h.Indexer.BeforeBatch = _ => phases.Add(_h.Jobs.GetSync(_h.PodcastId).Phase);

        // Act
        await _h.Processor.ProcessAsync(message, CancellationToken.None);

        // Assert
        phases.Should().OnlyContain(p => p == BacklogConfirmJobPhase.Running);
        var job = (await _h.Jobs.Get(_h.PodcastId))!;
        job.Phase.Should().Be(BacklogConfirmJobPhase.Completed);
        job.TotalEpisodes.Should().Be(120);
        job.ProcessedEpisodes.Should().Be(120);
        job.StartedUtc.Should().NotBeNull();
        job.CompletedUtc.Should().Be(_h.Now);
        job.LastProgressUtc!.Value.Kind.Should().Be(DateTimeKind.Utc);
        job.FailureReason.Should().BeNull();
        (await _h.Handoffs.Peek(_h.PodcastId, _h.Now)).Should().BeNull("one preview feeds one confirm");
    }

    [Fact(DisplayName =
        "A cold start of 500 new episodes whose single run would blow the on-demand budget converges: the batch size " +
        "halves until a batch fits, then all 500 are saved and enriched exactly once and the job completes.")]
    public async Task five_hundred_episodes_converge_under_a_budget_that_a_single_run_cannot_meet()
    {
        // Arrange
        var message = await Accept(500);
        _h.Indexer.BudgetEpisodes = 20;

        // Act
        await _h.Processor.ProcessAsync(message, CancellationToken.None);

        // Assert
        var job = (await _h.Jobs.Get(_h.PodcastId))!;
        job.Phase.Should().Be(BacklogConfirmJobPhase.Completed);
        job.ProcessedEpisodes.Should().Be(500);
        job.BatchSize.Should().BeLessThanOrEqualTo(20);
        _h.Indexer.Saved.Should().HaveCount(500);
        _h.Indexer.Saved.Values.Should().OnlyContain(times => times == 1, "no episode is saved twice");
        _h.Indexer.Enriched.Should().HaveCount(500, "every saved episode was enriched in the run that saved it");
    }

    [Fact(DisplayName =
        "Progress is persisted after every batch and only ever advances, so a job of 250 episodes writes its offset in " +
        "batch-size steps instead of holding everything until the end.")]
    public async Task progress_is_persisted_batch_by_batch_and_only_advances()
    {
        // Arrange
        var message = await Accept(250);

        // Act
        await _h.Processor.ProcessAsync(message, CancellationToken.None);

        // Assert
        var offsets = _h.Jobs.SaveLog.Select(x => x.ProcessedEpisodes).ToList();
        offsets.Should().BeInAscendingOrder();
        offsets.Distinct().Should().BeEquivalentTo(
            Enumerable.Range(0, 250 / BacklogConfirmJobRules.InitialBatchSize + 1)
                .Select(i => i * BacklogConfirmJobRules.InitialBatchSize));
    }

    [Fact(DisplayName =
        "When the worker dies mid-job and the queue redelivers the message after the stale window, the job resumes at " +
        "its persisted offset: episodes of finished batches are never submitted again and all 300 end up saved once.")]
    public async Task redelivery_after_a_crash_resumes_from_the_persisted_offset()
    {
        // Arrange
        var message = await Accept(300);
        using var cts = new CancellationTokenSource();
        _h.Indexer.BeforeBatch = call =>
        {
            if (call == 4)
            {
                cts.Cancel();
                throw new OperationCanceledException(cts.Token);
            }
        };

        // Act
        var crash = () => _h.Processor.ProcessAsync(message, cts.Token);
        await crash.Should().ThrowAsync<OperationCanceledException>();
        var midway = (await _h.Jobs.Get(_h.PodcastId))!;
        midway.Phase.Should().Be(BacklogConfirmJobPhase.Running);
        midway.ProcessedEpisodes.Should().Be(150);

        _h.Indexer.BeforeBatch = null;
        _h.Time.Advance(BacklogConfirmJobRules.StaleAfter + TimeSpan.FromSeconds(1));
        await _h.Processor.ProcessAsync(message, CancellationToken.None);

        // Assert
        (await _h.Jobs.Get(_h.PodcastId))!.Phase.Should().Be(BacklogConfirmJobPhase.Completed);
        _h.Indexer.Saved.Should().HaveCount(300);
        _h.Indexer.Saved.Values.Should().OnlyContain(times => times == 1);
        var finished = _h.Indexer.Batches.Take(3).SelectMany(b => b).ToHashSet();
        _h.Indexer.Batches.Skip(3).SelectMany(b => b).Should().NotIntersectWith(finished);
    }

    [Fact(DisplayName =
        "A job that keeps failing stops Failed with its progress kept and a reason, and confirming again resumes at " +
        "that offset: 400 episodes end up saved once with no duplicates.")]
    public async Task retry_after_partial_progress_converges_without_duplicates()
    {
        // Arrange
        var message = await Accept(400);
        _h.Indexer.BeforeBatch = call =>
        {
            if (call >= 4)
            {
                throw new InvalidOperationException("synthetic store error");
            }
        };

        // Act
        await _h.Processor.ProcessAsync(message, CancellationToken.None);
        var failed = (await _h.Jobs.Get(_h.PodcastId))!;
        _h.Indexer.BeforeBatch = null;
        var retry = await _h.Confirm(requirePreview: true);
        await _h.Processor.ProcessAsync(_h.LastMessage, CancellationToken.None);

        // Assert
        failed.Phase.Should().Be(BacklogConfirmJobPhase.Failed);
        failed.ProcessedEpisodes.Should().Be(150);
        failed.FailureReason.Should().NotBeNullOrWhiteSpace();
        retry.ResumedFromEpisode.Should().Be(150);
        (await _h.Jobs.Get(_h.PodcastId))!.Phase.Should().Be(BacklogConfirmJobPhase.Completed);
        _h.Indexer.Saved.Should().HaveCount(400);
        _h.Indexer.Saved.Values.Should().OnlyContain(times => times == 1);
    }

    [Fact(DisplayName =
        "A redelivered message for a Completed job does no work, because a duplicate queue delivery must never " +
        "re-run (or re-index) a finished confirm.")]
    public async Task a_redelivered_message_for_a_completed_job_is_a_no_op()
    {
        // Arrange
        var message = await Accept(60);
        await _h.Processor.ProcessAsync(message, CancellationToken.None);
        var batches = _h.Indexer.Batches.Count;

        // Act
        await _h.Processor.ProcessAsync(message, CancellationToken.None);

        // Assert
        _h.Indexer.Batches.Should().HaveCount(batches);
        (await _h.Jobs.Get(_h.PodcastId))!.Phase.Should().Be(BacklogConfirmJobPhase.Completed);
    }

    [Fact(DisplayName =
        "A message whose job has since been replaced by a newer confirm is superseded and does nothing, because only the " +
        "latest accepted confirm of a podcast may run.")]
    public async Task a_message_of_a_replaced_job_is_superseded()
    {
        // Arrange
        var first = await Accept(60);
        _h.Time.Advance(BacklogConfirmJobRules.StaleAfter + TimeSpan.FromSeconds(1));
        await _h.Preview(_h.NewEpisodes(60));
        await _h.Confirm(requirePreview: true);

        // Act
        await _h.Processor.ProcessAsync(first, CancellationToken.None);

        // Assert
        _h.Indexer.Batches.Should().BeEmpty();
        (await _h.Jobs.Get(_h.PodcastId))!.Phase.Should().Be(BacklogConfirmJobPhase.Queued);
    }

    [Fact(DisplayName =
        "A duplicate delivery while another worker's job is Running and fresh does nothing, because two workers must " +
        "not drive the same podcast at once (single-flight).")]
    public async Task a_duplicate_delivery_while_a_worker_is_alive_does_nothing()
    {
        // Arrange
        var message = await Accept(60);
        var job = (await _h.Jobs.Get(_h.PodcastId))!;
        job.Phase = BacklogConfirmJobPhase.Running;
        job.WorkerId = Guid.NewGuid();
        job.LastProgressUtc = _h.Now;
        await _h.Jobs.Save(job);
        _h.Time.Advance(TimeSpan.FromMinutes(1));

        // Act
        await _h.Processor.ProcessAsync(message, CancellationToken.None);

        // Assert
        _h.Indexer.Batches.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A confirm of a preview whose hand-off has expired by the time the worker runs fails the job with the " +
        "previewExpired reason and keeps its progress, and never walks the catalogue.")]
    public async Task an_expired_handoff_fails_a_required_preview_job_without_walking()
    {
        // Arrange
        var message = await Accept(60);
        _h.Time.Advance(BacklogConfirmJobRules.HandoffRetention + TimeSpan.FromMinutes(1));

        // Act
        await _h.Processor.ProcessAsync(message, CancellationToken.None);

        // Assert
        var job = (await _h.Jobs.Get(_h.PodcastId))!;
        job.Phase.Should().Be(BacklogConfirmJobPhase.Failed);
        job.FailureReason.Should().Be(BacklogConfirmJobRules.PreviewExpiredReason);
        _h.Indexer.Previews.Should().Be(0);
        _h.Indexer.Batches.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A direct confirm with no hand-off discovers inside the job (one preview walk), then imports in batches, so the " +
        "slow discovery no longer runs inside the HTTP request.")]
    public async Task a_direct_confirm_discovers_inside_the_job()
    {
        // Arrange
        var message = await Accept(0, requirePreview: false);
        _h.Indexer.Discoverable = _h.NewEpisodes(130);

        // Act
        await _h.Processor.ProcessAsync(message, CancellationToken.None);

        // Assert
        _h.Indexer.Previews.Should().Be(1);
        (await _h.Jobs.Get(_h.PodcastId))!.Phase.Should().Be(BacklogConfirmJobPhase.Completed);
        _h.Indexer.Saved.Should().HaveCount(130);
    }

    [Fact(DisplayName =
        "A direct confirm of a podcast that has nothing to import completes without saving, because a preview of " +
        "NotPerformed means there is no episode set to batch.")]
    public async Task a_direct_confirm_with_nothing_to_import_completes()
    {
        // Arrange
        var message = await Accept(0, requirePreview: false);

        // Act
        await _h.Processor.ProcessAsync(message, CancellationToken.None);

        // Assert
        (await _h.Jobs.Get(_h.PodcastId))!.Phase.Should().Be(BacklogConfirmJobPhase.Completed);
        _h.Indexer.Saved.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When another index holds the podcast's lease the job stops Failed with the lease reason and its progress " +
        "kept, because the hourly indexer and a batch must not run together and a retry resumes.")]
    public async Task a_held_lease_stops_the_job_resumably()
    {
        // Arrange
        var message = await Accept(100);
        _h.Indexer.ForcedStatus = IndexStatus.AlreadyRunning;

        // Act
        await _h.Processor.ProcessAsync(message, CancellationToken.None);

        // Assert
        var job = (await _h.Jobs.Get(_h.PodcastId))!;
        job.Phase.Should().Be(BacklogConfirmJobPhase.Failed);
        job.FailureReason.Should().Be(BacklogConfirmJobRules.LeaseHeldReason);
        job.ProcessedEpisodes.Should().Be(0);
    }

    [Fact(DisplayName =
        "When a worker loses the index lease while another worker now owns the job, then it leaves that worker's job " +
        "state untouched, because a loser must not overwrite or fail the winner.")]
    public async Task a_worker_that_lost_the_lease_does_not_overwrite_the_winners_job()
    {
        // Arrange
        var message = await Accept(100);
        var winner = Guid.NewGuid();
        _h.Indexer.ForcedStatus = IndexStatus.AlreadyRunning;
        _h.Indexer.BeforeBatch = _ =>
        {
            var stored = _h.Jobs.GetSync(_h.PodcastId);
            stored.WorkerId = winner;
            _h.Jobs.Save(stored).GetAwaiter().GetResult();
        };

        // Act
        await _h.Processor.ProcessAsync(message, CancellationToken.None);

        // Assert
        var job = (await _h.Jobs.Get(_h.PodcastId))!;
        job.WorkerId.Should().Be(winner);
        job.Phase.Should().Be(BacklogConfirmJobPhase.Running);
        job.FailureReason.Should().BeNull();
    }

    [Fact(DisplayName =
        "The stale window is longer than the queue visibility timeout, because a redelivered message must find the " +
        "previous worker either still fresh or already stale, never dropped at the boundary.")]
    public void the_stale_window_exceeds_the_queue_visibility_timeout()
    {
        // Arrange
        var visibility = TimeSpan.FromMinutes(5);

        // Act
        var stale = BacklogConfirmJobRules.StaleAfter;

        // Assert
        stale.Should().BeGreaterThan(visibility);
    }

    [Fact(DisplayName =
        "A batch even one episode wide keeps timing out, so the job stops Failed with the timed-out reason and its " +
        "progress kept, because it must stop rather than loop.")]
    public async Task an_unmeetable_budget_fails_the_job_resumably()
    {
        // Arrange
        var message = await Accept(30);
        _h.Indexer.BudgetEpisodes = 0;

        // Act
        await _h.Processor.ProcessAsync(message, CancellationToken.None);

        // Assert
        var job = (await _h.Jobs.Get(_h.PodcastId))!;
        job.Phase.Should().Be(BacklogConfirmJobPhase.Failed);
        job.FailureReason.Should().Be(BacklogConfirmJobRules.TimedOutReason);
        _h.Indexer.Batches.Count.Should().BeLessThan(BacklogConfirmJobRules.MaxConsecutiveBatchFailures + 3);
    }

    [Fact(DisplayName =
        "Each batch's saved episodes are pushed to search as the batch is persisted, and a failed push neither fails " +
        "the batch nor the job, because search sync must not roll back saved episodes.")]
    public async Task search_is_pushed_per_batch_and_a_push_failure_is_not_fatal()
    {
        // Arrange
        var message = await Accept(100);

        // Act
        await _h.Processor.ProcessAsync(message, CancellationToken.None);

        // Assert
        _h.SearchPushes.Should().HaveCount(2);
        _h.SearchPushes.SelectMany(x => x).Should().OnlyHaveUniqueItems().And.HaveCount(100);

        // Arrange (a second job whose pushes fail)
        _h.Time.Advance(BacklogConfirmJobRules.StaleAfter + TimeSpan.FromSeconds(1));
        _h.SearchPushError = new InvalidOperationException("synthetic search outage");
        var next = await Accept(50);

        // Act
        await _h.Processor.ProcessAsync(next, CancellationToken.None);

        // Assert
        (await _h.Jobs.Get(_h.PodcastId))!.Phase.Should().Be(BacklogConfirmJobPhase.Completed);
    }

    [Fact(DisplayName =
        "Batches run with the backlog context (UnixEpoch ReleasedSince, no hand-off lookup) and the batch as " +
        "PreviewedEpisodes, so each batch enriches only its own added episodes and never re-enriches the stored catalogue.")]
    public async Task batches_use_the_backlog_context_with_only_their_own_episodes()
    {
        // Arrange
        var message = await Accept(60);

        // Act
        await _h.Processor.ProcessAsync(message, CancellationToken.None);

        // Assert
        _h.Indexer.Contexts.Should().OnlyContain(c =>
            c.ReleasedSince == DateTime.UnixEpoch &&
            !c.UseBacklogPreviewHandoff &&
            c.PreviewedEpisodes != null &&
            c.ScopesEnrichmentToAddedAndMerged);
        _h.Indexer.Contexts.Select(c => c.PreviewedEpisodes!.Count).Sum().Should().Be(60);
    }

    [Fact(DisplayName =
        "Processing orders the preview's episodes deterministically (newest first, then id), so an offset persisted by " +
        "one worker means the same episodes to the worker that resumes.")]
    public async Task the_episode_order_is_deterministic()
    {
        // Arrange
        var message = await Accept(120);
        var expected = (await _h.Handoffs.TryGet(_h.PodcastId, _h.Now))!.Episodes
            .OrderByDescending(e => e.ReleaseUtc).ThenBy(e => e.Id).Select(e => e.Id).ToArray();

        // Act
        await _h.Processor.ProcessAsync(message, CancellationToken.None);

        // Assert
        _h.Indexer.Batches.SelectMany(b => b).Should().Equal(expected);
    }
}
