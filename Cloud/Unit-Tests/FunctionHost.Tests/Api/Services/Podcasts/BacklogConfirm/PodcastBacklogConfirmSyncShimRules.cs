using Api.Models;
using Api.Services.Podcasts;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using RedditPodcastPoster.Indexing.Models;
using RedditPodcastPoster.Models.Catalogue;
using Xunit;

namespace FunctionHost.Tests.Api.Services.Podcasts.BacklogConfirm;

/// <summary>
/// #1842 (part of #1668): the TEMPORARY <c>Prefer: respond-async</c> shim. Without the header and for a small kept preview
/// the confirm runs inline and answers the old synchronous outcome; in every other case the shim steps aside (null) so
/// the durable-job path answers exactly as in #1668. Removal: <see cref="BacklogConfirmSyncShimRules.RemovalCondition"/>.
/// </summary>
public class PodcastBacklogConfirmSyncShimRules
{
    private readonly BacklogConfirmHarness _h = new();

    [Fact(DisplayName =
        "Without a Prefer: respond-async header, a confirm of a small kept preview runs inline and returns the old " +
        "synchronous outcome (every episode saved), with no job document and no queue message, because old callers " +
        "still expect a 200 during the cross-repo rollout.")]
    public async Task header_absent_and_small_preview_runs_inline_with_the_old_result()
    {
        // Arrange
        var episodes = _h.NewEpisodes(5);
        await _h.Preview(episodes);

        // Act
        var result = await _h.Inline();

        // Assert
        result.Should().NotBeNull();
        result!.Status.Should().Be(PodcastIndexStatus.Ok);
        result.IndexResponse!.IndexStatus.Should().Be(IndexStatus.Performed);
        result.IndexResponse.UpdatedEpisodes!.Select(x => x.Episode.Id)
            .Should().BeEquivalentTo(episodes.Select(x => x.Id));
        _h.Indexer.Batches.Should().ContainSingle();
        (await _h.Jobs.Get(_h.PodcastId)).Should().BeNull("the inline path leaves no job document to orphan");
        _h.Queue.Messages.Should().BeEmpty();
        _h.SearchPushes.Should().ContainSingle().Which.Should().BeEquivalentTo(episodes.Select(x => x.Id));
    }

    [Fact(DisplayName =
        "The inline path forces the preview hand-off (a required hand-off, never a catalogue walk) and discards it once " +
        "saved, because a small count must not become an unbounded walk inside the HTTP request.")]
    public async Task inline_run_requires_the_handoff_and_consumes_it()
    {
        // Arrange
        await _h.Preview(_h.NewEpisodes(3));

        // Act
        await _h.Inline(requirePreview: false);

        // Assert
        var context = _h.Indexer.Contexts.Should().ContainSingle().Subject;
        context.UseBacklogPreviewHandoff.Should().BeTrue();
        context.RequireBacklogPreviewHandoff.Should().BeTrue();
        (await _h.Handoffs.Peek(_h.PodcastId, _h.Now)).Should().BeNull("one preview feeds one confirm");
    }

    [Fact(DisplayName =
        "With Prefer: respond-async the shim steps aside and runs nothing, so the route answers 202 with a job id exactly " +
        "as in #1668, even for a tiny backlog.")]
    public async Task header_present_steps_aside()
    {
        // Arrange
        await _h.Preview(_h.NewEpisodes(2));

        // Act
        var result = await _h.Inline(preferRespondAsync: true);
        var accepted = await _h.Confirm(requirePreview: true);

        // Assert
        result.Should().BeNull();
        accepted.Status.Should().Be(PodcastBacklogConfirmEnqueueStatus.Queued);
        accepted.JobId.Should().Be(BacklogConfirmJob.IdFor(_h.PodcastId));
        _h.Indexer.Batches.Should().BeEmpty();
        _h.Queue.Messages.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "A backlog larger than the threshold answers 202 regardless of the header, because only a small backlog can finish " +
        "inside the HTTP timeout.")]
    public async Task large_backlog_steps_aside_even_without_the_header()
    {
        // Arrange
        await _h.Preview(_h.NewEpisodes(300));

        // Act
        var result = await _h.Inline();

        // Assert
        result.Should().BeNull();
        _h.Indexer.Batches.Should().BeEmpty();
        (await _h.Handoffs.Peek(_h.PodcastId, _h.Now)).Should().NotBeNull("the job still needs the hand-off");
    }

    [Fact(DisplayName =
        "The threshold is inclusive: a preview of exactly the configured maximum runs inline and one more episode answers " +
        "202, and the default maximum is 25.")]
    public async Task threshold_boundary_is_inclusive()
    {
        // Arrange
        BacklogConfirmSyncShimOptions.DefaultMaxEpisodes.Should().Be(25);
        _h.ShimOptions.MaxEpisodes = 7;
        await _h.Preview(_h.NewEpisodes(8));

        // Act
        var over = await _h.Inline();
        await _h.Preview(_h.NewEpisodes(7));
        var exactly = await _h.Inline();

        // Assert
        over.Should().BeNull("8 episodes is over a maximum of 7");
        exactly.Should().NotBeNull("7 episodes is within a maximum of 7");
    }

    [Fact(DisplayName =
        "A non-positive configured maximum falls back to the default of 25 rather than disabling or removing the bound.")]
    public async Task non_positive_maximum_uses_the_default()
    {
        // Arrange
        _h.ShimOptions.MaxEpisodes = 0;
        await _h.Preview(_h.NewEpisodes(26));

        // Act
        var result = await _h.Inline();

        // Assert
        result.Should().BeNull();
    }

    [Fact(DisplayName =
        "The off switch disables the shim entirely: a small backlog without the header answers 202 like a large one, and " +
        "nothing is indexed inline.")]
    public async Task off_switch_always_steps_aside()
    {
        // Arrange
        _h.ShimOptions.Enabled = false;
        await _h.Preview(_h.NewEpisodes(2));

        // Act
        var result = await _h.Inline();

        // Assert
        result.Should().BeNull();
        _h.Indexer.Batches.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A confirm with no live preview is never inline, because its size is unknown and a cold catalogue walk cannot be " +
        "bounded: a direct confirm answers 202, and a confirm of a preview still answers the unchanged 409 previewExpired.")]
    public async Task no_live_preview_is_never_inline()
    {
        // Arrange (nothing previewed)

        // Act
        var direct = await _h.Inline(requirePreview: false);
        var ofPreview = await _h.Inline(requirePreview: true);
        var enqueue = await _h.Confirm(requirePreview: true);

        // Assert
        direct.Should().BeNull();
        ofPreview.Should().BeNull();
        enqueue.Status.Should().Be(PodcastBacklogConfirmEnqueueStatus.PreviewExpired);
        _h.Indexer.Batches.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "While a fresh job holds the podcast the shim steps aside and the route answers the unchanged 409 " +
        "indexingInProgress, because an inline run must not race a job's batches.")]
    public async Task fresh_job_keeps_the_409()
    {
        // Arrange
        await _h.Preview(_h.NewEpisodes(300));
        await _h.Confirm(requirePreview: true);
        await _h.Preview(_h.NewEpisodes(3));

        // Act
        var result = await _h.Inline();
        var second = await _h.Confirm(requirePreview: true);

        // Assert
        result.Should().BeNull();
        second.Status.Should().Be(PodcastBacklogConfirmEnqueueStatus.AlreadyRunning);
        _h.Indexer.Batches.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "An unknown podcast or one that cannot be indexed steps aside, so the route keeps its 404 and 400 answers.")]
    public async Task unresolvable_podcast_steps_aside()
    {
        // Arrange
        await _h.Preview(_h.NewEpisodes(2));
        _h.Indexer.ResolveFailure = IndexStatus.NotFound;

        // Act
        var result = await _h.Inline();

        // Assert
        result.Should().BeNull();
    }

    [Fact(DisplayName =
        "When the inline run finds another index holding the podcast's lease it answers AlreadyRunning (409), saves no " +
        "job and queues nothing, so no lease or job is left behind.")]
    public async Task inline_lease_held_is_a_409_and_leaves_nothing()
    {
        // Arrange
        await _h.Preview(_h.NewEpisodes(4));
        _h.Indexer.ForcedStatus = IndexStatus.AlreadyRunning;

        // Act
        var result = await _h.Inline();

        // Assert
        result!.Status.Should().Be(PodcastIndexStatus.AlreadyRunning);
        (await _h.Jobs.Get(_h.PodcastId)).Should().BeNull();
        _h.Queue.Messages.Should().BeEmpty();
        _h.SearchPushes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When the inline run is cut off by the on-demand budget it steps aside to the 202 job instead of a 504, the kept " +
        "preview survives and the fallback job saves every episode, because the shim must never time out a caller.")]
    public async Task inline_timeout_falls_back_to_the_job()
    {
        // Arrange
        var episodes = _h.NewEpisodes(6);
        await _h.Preview(episodes);
        _h.Indexer.BudgetEpisodes = 3;

        // Act
        var result = await _h.Inline();
        var accepted = await _h.Confirm(requirePreview: true);
        await _h.Processor.ProcessAsync(_h.LastMessage, CancellationToken.None);

        // Assert
        result.Should().BeNull();
        accepted.Status.Should().Be(PodcastBacklogConfirmEnqueueStatus.Queued);
        (await _h.Jobs.Get(_h.PodcastId))!.Phase.Should().Be(BacklogConfirmJobPhase.Completed);
        _h.Indexer.Saved.Keys.Should().BeEquivalentTo(episodes.Select(x => x.Id));
    }

    [Fact(DisplayName =
        "A required hand-off that vanishes between the size check and the run is the unchanged 409 previewExpired, but a " +
        "direct confirm falls back to the 202 job, because only a confirm of a preview promised that hand-off.")]
    public async Task handoff_lost_mid_run_keeps_the_contract_of_each_confirm_kind()
    {
        // Arrange
        await _h.Preview(_h.NewEpisodes(2));
        _h.Indexer.ForcedStatus = IndexStatus.PreviewExpired;

        // Act
        var ofPreview = await _h.Inline(requirePreview: true);
        var direct = await _h.Inline(requirePreview: false);

        // Assert
        ofPreview!.Status.Should().Be(PodcastIndexStatus.PreviewExpired);
        direct.Should().BeNull();
    }

    [Fact(DisplayName =
        "A failure of the inline run is reported as Failed (500) with no job document and no queue message, so a failed " +
        "inline run leaves nothing to orphan and the curator can simply confirm again.")]
    public async Task inline_failure_is_failed_and_leaves_nothing()
    {
        // Arrange
        await _h.Preview(_h.NewEpisodes(4));
        _h.Indexer.Failure = new InvalidOperationException("provider failed");

        // Act
        var result = await _h.Inline();

        // Assert
        result!.Status.Should().Be(PodcastIndexStatus.Failed);
        (await _h.Jobs.Get(_h.PodcastId)).Should().BeNull();
        _h.Queue.Messages.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A search-push failure does not fail the inline confirm: the episodes are saved and the old 200 shape is kept with " +
        "an Unknown search state, because search is refreshed by the pull indexer too.")]
    public async Task search_push_failure_does_not_fail_the_inline_confirm()
    {
        // Arrange
        await _h.Preview(_h.NewEpisodes(2));
        _h.SearchPushError = new InvalidOperationException("search down");

        // Act
        var result = await _h.Inline();

        // Assert
        result!.Status.Should().Be(PodcastIndexStatus.Ok);
        result.SearchIndexer.Should().BeNull();
    }

    [Fact(DisplayName =
        "Serving a request inline logs a Warning that starts with the stable prefix 'BacklogConfirmSyncShim:', but a caller " +
        "that sent Prefer: respond-async or a switched-off shim logs nothing under that prefix, so prefix hits mean an old " +
        "caller was served and zero hits means the shim can be removed.")]
    public async Task only_old_callers_hit_the_stable_log_prefix()
    {
        // Arrange
        await _h.Preview(_h.NewEpisodes(2));

        // Act
        await _h.Inline(preferRespondAsync: true);
        _h.ShimOptions.Enabled = false;
        await _h.Inline();
        _h.ShimOptions.Enabled = true;
        await _h.Inline();

        // Assert
        BacklogConfirmSyncShimRules.LogPrefix.Should().Be("BacklogConfirmSyncShim:");
        _h.Mocker.GetMock<ILogger<PodcastBacklogConfirmSyncShim>>().Verify(
            x => x.Log(
                It.IsAny<LogLevel>(),
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) => state!.ToString()!.StartsWith("BacklogConfirmSyncShim:")),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
        _h.Mocker.GetMock<ILogger<PodcastBacklogConfirmSyncShim>>().Verify(
            x => x.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) =>
                    state!.ToString()!.StartsWith("BacklogConfirmSyncShim:") && state.ToString()!.Contains("running inline")),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Theory(DisplayName =
        "The Prefer header asks for the 202 job only when it lists respond-async (any case, among other preferences), " +
        "because RFC 7240 allows several comma-separated preferences and repeated headers.")]
    [InlineData("respond-async", true)]
    [InlineData("Respond-Async", true)]
    [InlineData("wait=10, respond-async", true)]
    [InlineData("return=minimal ; respond-async", false)]
    [InlineData("respond-async;wait=5", true)]
    [InlineData("wait=10", false)]
    [InlineData("respond-asynchronous", false)]
    [InlineData("", false)]
    public void prefer_header_parsing(string value, bool expected)
    {
        // Arrange

        // Act
        var result = PreferHeader.WantsRespondAsync([value]);

        // Assert
        result.Should().Be(expected);
        PreferHeader.WantsRespondAsync(null).Should().BeFalse();
        PreferHeader.WantsRespondAsync(["wait=1", "respond-async"]).Should().BeTrue("repeated headers are all read");
    }
}
