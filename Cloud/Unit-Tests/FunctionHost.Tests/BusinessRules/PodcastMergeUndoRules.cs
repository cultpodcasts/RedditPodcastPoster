using Api.Models;
using Api.Services.Podcasts;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using RedditPodcastPoster.CloudflareRedirect.Models;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using Xunit;

namespace FunctionHost.Tests.BusinessRules;

/// <summary>Undo of a podcast merge (#2181).</summary>
public partial class PodcastMergeCommandRules
{
    private Task<PodcastMergeEnqueueResult> PostUndo(Guid mergeId, Guid? targetId = null) =>
        new PodcastMergeUndoService(
                _jobs, _backups, _mergeLocks, _kindLocks, _kindJobs.Object, _queue.Object, TimeProvider.System,
                NullLogger<PodcastMergeUndoService>.Instance)
            .EnqueueAsync(new PodcastMergeUndoCommand(targetId ?? _target.Id, mergeId), CancellationToken.None);

    private async Task<ParentMergeJob> UndoAndWork(Guid mergeId)
    {
        (await PostUndo(mergeId)).Status.Should().Be(PodcastMergeEnqueueStatus.Queued);
        await Work(mergeId);
        return (await _jobs.Get(mergeId))!;
    }

    /// <summary>Another writer changes the target's row after the merge.</summary>
    private async Task ChangeAfterMerge(Guid episodeId)
    {
        await Edit(_target.Id, episodeId, x => x.Title = _fixture.CreateShortTitle());
        _episodes.ETags[episodeId] = _fixture.CreateShortTitle();
    }

    [Fact(DisplayName =
        "Undo puts a completed merge back: the moved episode and the merged one are under the source again, the target " +
        "episode loses what the merge added, and the source podcast and its pages are live again.")]
    public async Task undo_puts_the_merge_back()
    {
        // Arrange
        var alone = Stored(_source);
        var subject = _fixture.CreateShortTitle();
        var (from, into) = Duplicate(from: x => x.Subjects = [subject]);
        var merge = await PostAndWork();

        // Act
        var job = await UndoAndWork(merge.Id);

        // Assert
        job.Phase.Should().Be(ParentMergeJobPhase.Undone);
        job.Restored.Should().Be(2);
        job.Skipped.Should().BeEmpty();
        (await _episodes.GetEpisode(_source.Id, alone.Id)).Should().NotBeNull();
        (await _episodes.GetEpisode(_target.Id, alone.Id)).Should().BeNull();
        (await _episodes.GetEpisode(_source.Id, from.Id)).Should().NotBeNull();
        (await _episodes.GetEpisode(_target.Id, into.Id))!.Subjects.Should().BeEmpty();
        var source = (await _podcasts.GetPodcast(_source.Id))!;
        source.IsRemoved().Should().BeFalse();
        source.MergedInto.Should().BeNull();
        _redirects.Verify(
            x => x.RemovePodcastRedirect(new PodcastRedirect(_source.Name, _target.Name)), Times.Once);
        _mergeLocks.IsHeld(_target.Id).Should().BeFalse();
        _mergeLocks.IsHeld(_source.Id).Should().BeFalse();
    }

    [Fact(DisplayName = "An episode changed since the merge is not touched by undo and is listed; the rest are restored.")]
    public async Task changed_episode_is_skipped()
    {
        // Arrange
        var changed = Stored(_source);
        var untouched = Stored(_source);
        var merge = await PostAndWork();
        await ChangeAfterMerge(changed.Id);

        // Act
        var job = await UndoAndWork(merge.Id);

        // Assert
        job.Restored.Should().Be(1);
        job.Skipped.Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new ParentMergeSkipped
                {Id = changed.Id, Reason = PodcastMergeJobRunner.ChangedSinceMerge});
        (await _episodes.GetEpisode(_target.Id, changed.Id)).Should().NotBeNull();
        (await _episodes.GetEpisode(_source.Id, changed.Id)).Should().BeNull();
        (await _episodes.GetEpisode(_source.Id, untouched.Id)).Should().NotBeNull();
    }

    [Fact(DisplayName =
        "When the episode another was merged into has changed since, undo leaves it and does not bring the other back.")]
    public async Task changed_merge_target_keeps_both_as_they_are()
    {
        // Arrange
        var subject = _fixture.CreateShortTitle();
        var (from, into) = Duplicate(from: x => x.Subjects = [subject]);
        var merge = await PostAndWork();
        await ChangeAfterMerge(into.Id);

        // Act
        var job = await UndoAndWork(merge.Id);

        // Assert
        job.Skipped.Should().ContainSingle().Which.Id.Should().Be(from.Id);
        (await _episodes.GetEpisode(_target.Id, into.Id))!.Subjects.Should().Contain(subject);
        (await _episodes.GetEpisode(_source.Id, from.Id)).Should().BeNull();
    }

    [Fact(DisplayName =
        "A change to the target's row that lands just before undo deletes it is kept: both copies stay and the " +
        "episode is listed (#2238).")]
    public async Task change_before_the_delete_is_kept()
    {
        // Arrange
        var episode = Stored(_source);
        var merge = await PostAndWork();
        var title = _fixture.CreateShortTitle();
        _episodes.BeforeDelete = (podcastId, _) =>
        {
            if (podcastId == _target.Id)
            {
                Edit(_target.Id, episode.Id, x => x.Title = title).GetAwaiter().GetResult();
            }
        };

        // Act
        var job = await UndoAndWork(merge.Id);

        // Assert
        job.Phase.Should().Be(ParentMergeJobPhase.Undone);
        job.Restored.Should().Be(0);
        job.Skipped.Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new ParentMergeSkipped
                {Id = episode.Id, Reason = PodcastMergeJobRunner.BothCopiesKept});
        (await _episodes.GetEpisode(_target.Id, episode.Id))!.Title.Should().Be(title);
        (await _episodes.GetEpisode(_source.Id, episode.Id)).Should().NotBeNull();
    }

    [Fact(DisplayName = "Undo keeps the post state the merge carried, so nothing is posted twice.")]
    public async Task carried_post_state_stays()
    {
        // Arrange
        var (from, into) = Duplicate(from: x => x.Posted = true);
        var merge = await PostAndWork();

        // Act
        await UndoAndWork(merge.Id);

        // Assert
        (await _episodes.GetEpisode(_target.Id, into.Id))!.Posted.Should().BeTrue();
        (await _episodes.GetEpisode(_source.Id, from.Id))!.Posted.Should().BeTrue();
    }

    [Fact(DisplayName = "A search write that fails stops the undo before the target row is deleted; sending it again finishes.")]
    public async Task failed_search_write_can_be_sent_again()
    {
        // Arrange
        var episode = Stored(_source);
        var merge = await PostAndWork();
        _searchWorks = false;
        var stopped = await UndoAndWork(merge.Id);
        var keptOnTarget = await _episodes.GetEpisode(_target.Id, episode.Id);
        _searchWorks = true;

        // Act
        var job = await UndoAndWork(merge.Id);

        // Assert
        stopped.Phase.Should().Be(ParentMergeJobPhase.Failed);
        keptOnTarget.Should().NotBeNull();
        job.Phase.Should().Be(ParentMergeJobPhase.Undone);
        job.Restored.Should().Be(1);
        (await _episodes.GetEpisode(_target.Id, episode.Id)).Should().BeNull();
        (await _episodes.GetEpisode(_source.Id, episode.Id)).Should().NotBeNull();
    }

    [Fact(DisplayName = "Undo of a merge that stopped part way takes the copy it made off the target and keeps the source's.")]
    public async Task stopped_merge_is_undone()
    {
        // Arrange
        var episode = Stored(_source);
        var merge = await StoppedMerge();

        // Act
        var job = await UndoAndWork(merge.Id);

        // Assert
        job.Phase.Should().Be(ParentMergeJobPhase.Undone);
        job.Skipped.Should().BeEmpty();
        (await _episodes.GetEpisode(_target.Id, episode.Id)).Should().BeNull();
        (await _episodes.GetEpisode(_source.Id, episode.Id)).Should().NotBeNull();
    }

    [Theory(DisplayName =
        "A merge that fails at any write of its last step can be undone: the source is live and the episode is back under it.")]
    [InlineData("outcome")]
    [InlineData("redirect")]
    [InlineData("save")]
    public async Task merge_failed_at_the_last_step_is_undone(string failure)
    {
        // Arrange
        var episode = Stored(_source);
        _backups.FailRecordOutcome = id => failure == "outcome" && id == _source.Id;
        _podcasts.FailSave = podcast => failure == "save" && podcast.MergedInto != null;
        if (failure == "redirect")
        {
            _redirects.Setup(x => x.CreatePodcastRedirect(It.IsAny<PodcastRedirect>()))
                .ThrowsAsync(new InvalidOperationException(_fixture.CreateShortTitle()));
        }

        var merge = await PostAndWork();
        _backups.FailRecordOutcome = null;
        _podcasts.FailSave = null;

        // Act
        var job = await UndoAndWork(merge.Id);

        // Assert
        merge.Phase.Should().Be(ParentMergeJobPhase.Failed);
        job.Phase.Should().Be(ParentMergeJobPhase.Undone);
        var source = (await _podcasts.GetPodcast(_source.Id))!;
        source.IsRemoved().Should().BeFalse();
        source.MergedInto.Should().BeNull();
        (await _episodes.GetEpisode(_source.Id, episode.Id)).Should().NotBeNull();
        (await _episodes.GetEpisode(_target.Id, episode.Id)).Should().BeNull();
        // The redirect may have been written only when the failure came after it.
        _redirects.Verify(
            x => x.RemovePodcastRedirect(new PodcastRedirect(_source.Name, _target.Name)),
            failure == "outcome" ? Times.Never() : Times.Once());
    }

    [Fact(DisplayName = "An undo is still possible after the merge's status has expired, from its backup.")]
    public async Task expired_status_is_rebuilt_from_the_backup()
    {
        // Arrange
        var episode = Stored(_source);
        var merge = await PostAndWork();
        _jobs.Expire(merge.Id);

        // Act
        var job = await UndoAndWork(merge.Id);

        // Assert
        job.Phase.Should().Be(ParentMergeJobPhase.Undone);
        (await _episodes.GetEpisode(_source.Id, episode.Id)).Should().NotBeNull();
    }

    [Fact(DisplayName = "A merge that is already undone cannot be undone again.")]
    public async Task second_undo_is_refused()
    {
        // Arrange
        Stored(_source);
        var merge = await PostAndWork();
        await UndoAndWork(merge.Id);
        _sent.Clear();

        // Act
        var result = await PostUndo(merge.Id);

        // Assert
        result.Status.Should().Be(PodcastMergeEnqueueStatus.Conflict);
        result.Error.Should().Be(PodcastMergeUndoService.AlreadyUndoneError);
        _sent.Should().BeEmpty();
    }

    [Fact(DisplayName = "A merge that is still queued cannot be undone.")]
    public async Task queued_merge_cannot_be_undone()
    {
        // Arrange
        Stored(_source);
        var merge = await Post();
        _sent.Clear();

        // Act
        var result = await PostUndo(merge.MergeId!.Value);

        // Assert
        result.Error.Should().Be(PodcastMergeUndoService.StillRunningError);
        _sent.Should().BeEmpty();
    }

    [Fact(DisplayName = "An undo is found only under the merge's own target podcast.")]
    public async Task undo_under_another_target_is_not_found()
    {
        // Arrange
        Stored(_source);
        var merge = await PostAndWork();

        // Act
        var result = await PostUndo(merge.Id, _source.Id);

        // Assert
        result.Status.Should().Be(PodcastMergeEnqueueStatus.NotFound);
    }

    [Fact(DisplayName = "When the target podcast has been removed since the merge, undo changes nothing.")]
    public async Task removed_target_stops_the_undo()
    {
        // Arrange
        var episode = Stored(_source);
        var merge = await PostAndWork();
        var target = (await _podcasts.GetPodcast(_target.Id))!;
        target.Removed = true;
        await _podcasts.Save(target);

        // Act
        var job = await UndoAndWork(merge.Id);

        // Assert
        job.Phase.Should().Be(ParentMergeJobPhase.Failed);
        (await _episodes.GetEpisode(_target.Id, episode.Id)).Should().NotBeNull();
        (await _podcasts.GetPodcast(_source.Id))!.IsRemoved().Should().BeTrue();
    }
}
