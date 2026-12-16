using Api.Models;
using Api.Services.Podcasts;
using FluentAssertions;
using RedditPodcastPoster.Models.Catalogue;
using Xunit;

namespace FunctionHost.Tests.Api.Services.Podcasts.BacklogConfirm;

/// <summary>#1668: the status query reads the job document and changes nothing (CQRS).</summary>
public class PodcastBacklogConfirmStatusRules
{
    private readonly BacklogConfirmHarness _h = new();

    [Fact(DisplayName = "A podcast with no job (never run, or expired by its ttl) reads as Idle, not as an error.")]
    public async Task no_job_is_idle()
    {
        // Act
        var result = await _h.Status.GetAsync(_h.PodcastName, CancellationToken.None);

        // Assert
        result.Status.Should().Be(PodcastBacklogConfirmJobQueryStatus.Idle);
    }

    [Fact(DisplayName =
        "The status of a running job reports its progress counts and UTC stamps from the job document, so the client " +
        "can show 'n of m episodes' while it polls.")]
    public async Task running_job_reports_progress()
    {
        // Arrange
        await _h.Preview(_h.NewEpisodes(200));
        await _h.Confirm(requirePreview: true);
        var message = _h.LastMessage;
        using var cts = new CancellationTokenSource();
        _h.Indexer.BeforeBatch = call =>
        {
            if (call != 3) return;
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        };
        var crash = () => _h.Processor.ProcessAsync(message, cts.Token);
        await crash.Should().ThrowAsync<OperationCanceledException>();

        // Act
        var result = await _h.Status.GetAsync(_h.PodcastName, CancellationToken.None);

        // Assert
        result.Status.Should().Be(PodcastBacklogConfirmJobQueryStatus.Running);
        result.JobId.Should().Be(BacklogConfirmJob.IdFor(_h.PodcastId));
        result.TotalEpisodes.Should().Be(200);
        result.ProcessedEpisodes.Should().Be(100);
        result.LastProgressUtc.Should().NotBeNull();
    }

    [Fact(DisplayName =
        "A Running job whose heartbeat is older than the stale window reads as Failed with the worker-stopped reason " +
        "and its progress, never as authoritative Running, so a dead worker does not look alive.")]
    public async Task a_running_job_with_a_dead_heartbeat_reads_failed()
    {
        // Arrange
        await _h.Preview(_h.NewEpisodes(100));
        await _h.Confirm(requirePreview: true);
        var job = (await _h.Jobs.Get(_h.PodcastId))!;
        job.Phase = BacklogConfirmJobPhase.Running;
        job.ProcessedEpisodes = 50;
        job.LastProgressUtc = _h.Now;
        await _h.Jobs.Save(job);
        _h.Time.Advance(BacklogConfirmJobRules.StaleAfter + TimeSpan.FromSeconds(1));

        // Act
        var result = await _h.Status.GetAsync(_h.PodcastName, CancellationToken.None);

        // Assert
        result.Status.Should().Be(PodcastBacklogConfirmJobQueryStatus.Failed);
        result.FailureReason.Should().Be(BacklogConfirmJobRules.WorkerStoppedReason);
        result.ProcessedEpisodes.Should().Be(50);
    }

    [Fact(DisplayName =
        "A Queued job that never started within the stale window reads as Failed with the never-started reason, " +
        "because the queue host may have poisoned its message.")]
    public async Task a_queued_job_that_never_started_reads_failed()
    {
        // Arrange
        await _h.Preview(_h.NewEpisodes(100));
        await _h.Confirm(requirePreview: true);
        _h.Time.Advance(BacklogConfirmJobRules.StaleAfter + TimeSpan.FromSeconds(1));

        // Act
        var result = await _h.Status.GetAsync(_h.PodcastName, CancellationToken.None);

        // Assert
        result.Status.Should().Be(PodcastBacklogConfirmJobQueryStatus.Failed);
        result.FailureReason.Should().Be(BacklogConfirmJobRules.NeverStartedReason);
    }

    [Fact(DisplayName =
        "Completed and Failed jobs read back as stored (phase, counts, reason), and reading changes nothing in the store.")]
    public async Task terminal_jobs_read_back_and_reading_writes_nothing()
    {
        // Arrange
        await _h.Preview(_h.NewEpisodes(90));
        await _h.Confirm(requirePreview: true);
        await _h.Processor.ProcessAsync(_h.LastMessage, CancellationToken.None);
        var savesBefore = _h.Jobs.Saves;

        // Act
        var result = await _h.Status.GetAsync(_h.PodcastName, CancellationToken.None);

        // Assert
        result.Status.Should().Be(PodcastBacklogConfirmJobQueryStatus.Completed);
        result.TotalEpisodes.Should().Be(90);
        result.ProcessedEpisodes.Should().Be(90);
        result.CompletedUtc.Should().NotBeNull();
        _h.Jobs.Saves.Should().Be(savesBefore);
    }
}
