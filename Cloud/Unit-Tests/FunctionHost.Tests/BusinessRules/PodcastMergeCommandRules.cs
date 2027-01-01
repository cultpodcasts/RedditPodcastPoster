using System.Text.Json;
using Api.Models;
using Api.Services.Podcasts;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using RedditPodcastPoster.Cloudflare.Models;
using RedditPodcastPoster.CloudflareRedirect.Models;
using RedditPodcastPoster.CloudflareRedirect.Services;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.YouTube;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Matching;
using RedditPodcastPoster.PodcastServices.Updaters;
using RedditPodcastPoster.Search.Models;
using RedditPodcastPoster.UrlShortening.Services;
using Xunit;

namespace FunctionHost.Tests.BusinessRules;

public partial class PodcastMergeCommandRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly InMemoryPodcastRepository _podcasts = new();
    private readonly InMemoryEpisodeRepository _episodes = new() {Partitioned = true};
    private readonly InMemoryParentMergeLockStore _mergeLocks = new();
    private readonly InMemoryParentKindTransferLockStore _kindLocks = new();
    private readonly InMemoryParentIndexingLockStore _indexingLocks = new();
    private readonly InMemoryParentMergeJobStore _jobs = new();
    private readonly InMemoryParentMergeBackupStore _backups = new();
    private readonly Mock<IParentKindTransferJobStore> _kindJobs;
    private readonly Mock<IEpisodeMerger> _merger;
    private readonly Mock<IPlayableSearchDocumentSwap> _search;
    private readonly Mock<ID1SearchSyncClient> _d1;
    private readonly Mock<IShortnerService> _shortner;
    private readonly Mock<IRedirectService> _redirects;
    private readonly Mock<IEpisodeServiceMaterialiser> _materialiser;
    private readonly Mock<IPodcastMergeQueue> _queue;
    private readonly Dictionary<Guid, EpisodeMatchLookup> _matches = new();
    private readonly List<PodcastMergeQueueMessage> _sent = [];
    private readonly Moq.AutoMock.AutoMocker _mocker = new();
    private readonly Podcast _target;
    private readonly Podcast _source;
    private bool _searchWorks = true;

    public PodcastMergeCommandRules()
    {
        _kindJobs = _mocker.GetMock<IParentKindTransferJobStore>();
        _merger = _mocker.GetMock<IEpisodeMerger>();
        _merger
            .Setup(x => x.FindMatch(It.IsAny<PodcastBase>(), It.IsAny<Episode>(), It.IsAny<IReadOnlyList<Episode>>()))
            .Returns((Podcast _, Episode incoming, IReadOnlyList<Episode> _) =>
                _matches.GetValueOrDefault(incoming.Id, new EpisodeMatchLookup(null, false)));
        _search = _mocker.GetMock<IPlayableSearchDocumentSwap>();
        _search
            .Setup(x => x.UploadAsync(It.IsAny<IReadOnlyList<EpisodeSearchRecord>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _searchWorks);
        _search
            .Setup(x => x.DeleteAsync(It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _searchWorks);
        _d1 = _mocker.GetMock<ID1SearchSyncClient>();
        _shortner = _mocker.GetMock<IShortnerService>();
        _shortner
            .Setup(x => x.Redirect(It.IsAny<PodcastEpisode>(), It.IsAny<string>()))
            .ReturnsAsync(new WriteResult(true));
        _redirects = _mocker.GetMock<IRedirectService>();
        _redirects.Setup(x => x.IsPodcastRedirectSafe(It.IsAny<PodcastRedirect>())).ReturnsAsync(true);
        _redirects.Setup(x => x.CreatePodcastRedirect(It.IsAny<PodcastRedirect>())).ReturnsAsync(true);
        _redirects.Setup(x => x.RemovePodcastRedirect(It.IsAny<PodcastRedirect>())).ReturnsAsync(true);
        _shortner.Setup(x => x.Restore(It.IsAny<PodcastEpisode>())).ReturnsAsync(new WriteResult(true));
        _materialiser = _mocker.GetMock<IEpisodeServiceMaterialiser>();
        _queue = _mocker.GetMock<IPodcastMergeQueue>();
        _queue
            .Setup(x => x.EnqueueAsync(It.IsAny<PodcastMergeQueueMessage>(), It.IsAny<CancellationToken>()))
            .Callback((PodcastMergeQueueMessage message, CancellationToken _) => _sent.Add(message))
            .Returns(Task.CompletedTask);
        _target = Podcast();
        _source = Podcast();
    }

    private Podcast Podcast()
    {
        var podcast = _fixture.CreatePodcast(p =>
        {
            p.Id = _fixture.CreateGuid();
            p.Name = _fixture.CreateShortTitle();
            p.Removed = null;
        });
        _podcasts.Seed(podcast);
        return podcast;
    }

    private Episode Stored(Podcast podcast, Action<Episode>? configure = null)
    {
        var episode = _fixture.CreateStoredEpisode(podcast, e =>
        {
            e.Removed = false;
            e.Posted = false;
            e.TweetPost = null;
            e.OldTweeted = null;
            e.BlueskyPost = null;
            e.OldBlueskyPosted = null;
            e.Services = null;
            e.Ids = null;
            e.Subjects = [];
            e.RemovedSubjects = [];
            configure?.Invoke(e);
        });
        _episodes.Seed(episode);
        return episode;
    }

    /// <summary>A source episode that matches a target episode, so the merge folds one into the other.</summary>
    private (Episode From, Episode Into) Duplicate(Action<Episode>? from = null, Action<Episode>? into = null)
    {
        var sourceEpisode = Stored(_source, from);
        var targetEpisode = Stored(_target, into);
        _matches[sourceEpisode.Id] = new EpisodeMatchLookup(targetEpisode, false);
        return (sourceEpisode, targetEpisode);
    }

    private PodcastMergePreviewService Preview() =>
        new(_podcasts, _episodes, _merger.Object, NullLogger<PodcastMergePreviewService>.Instance);

    private Task<PodcastMergeEnqueueResult> Post() =>
        new PodcastMergeEnqueueService(
                Preview(), _mergeLocks, _kindLocks, _kindJobs.Object, _jobs, _queue.Object, TimeProvider.System,
                NullLogger<PodcastMergeEnqueueService>.Instance)
            .EnqueueAsync(new PodcastMergeCommand(_target.Id, _source.Id), CancellationToken.None);

    private Task Work(Guid mergeId) =>
        new PodcastMergeJobRunner(
                _jobs, _backups, _mergeLocks, _kindLocks, _kindJobs.Object, _indexingLocks, Preview(), _podcasts,
                _episodes, _search.Object, _d1.Object, _shortner.Object, _redirects.Object,
                _materialiser.Object, TimeProvider.System,
                NullLogger<PodcastMergeJobRunner>.Instance)
            .RunAsync(mergeId, CancellationToken.None);

    private async Task<ParentMergeJob> PostAndWork()
    {
        var accepted = await Post();
        await Work(accepted.MergeId!.Value);
        return (await _jobs.Get(accepted.MergeId!.Value))!;
    }

    private void NothingWasWritten()
    {
        _episodes.SavedEpisodes.Should().BeEmpty();
        _podcasts.SavedPodcasts.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A merge with any conflicting episode is refused before any write: no job, no message and no claim is left.")]
    public async Task conflict_refuses_the_whole_merge()
    {
        // Arrange
        Stored(_source);
        var unclear = Stored(_source);
        _matches[unclear.Id] = new EpisodeMatchLookup(null, true);

        // Act
        var result = await Post();

        // Assert
        result.Status.Should().Be(PodcastMergeEnqueueStatus.Conflict);
        _sent.Should().BeEmpty();
        _mergeLocks.IsHeld(_target.Id).Should().BeFalse();
        _mergeLocks.IsHeld(_source.Id).Should().BeFalse();
        NothingWasWritten();
    }

    [Fact(DisplayName = "A podcast that another merge holds cannot be merged.")]
    public async Task held_by_a_merge_is_refused()
    {
        // Arrange
        await _mergeLocks.TryAcquire(_source.Id, _fixture.CreateGuid(), TimeProvider.System.GetUtcNow().UtcDateTime,
            PodcastMergeClaim.StaleAfter);

        // Act
        var result = await Post();

        // Assert
        result.Status.Should().Be(PodcastMergeEnqueueStatus.Conflict);
        result.Error.Should().Be(PodcastMergeEnqueueService.HeldByMergeError);
        _mergeLocks.IsHeld(_target.Id).Should().BeFalse();
    }

    [Fact(DisplayName = "A podcast that a kind transfer holds cannot be merged.")]
    public async Task held_by_a_kind_transfer_is_refused()
    {
        // Arrange
        _kindLocks.SeedMarker(_target.Id, TimeProvider.System.GetUtcNow().UtcDateTime);

        // Act
        var result = await Post();

        // Assert
        result.Status.Should().Be(PodcastMergeEnqueueStatus.Conflict);
        result.Error.Should().Be(PodcastMergeEnqueueService.HeldByTransferError);
        _mergeLocks.IsHeld(_target.Id).Should().BeFalse();
    }

    [Fact(DisplayName =
        "An accepted merge is queued with both podcasts claimed, lowest id first, and nothing else is written by the command.")]
    public async Task accepted_merge_is_queued_and_claimed()
    {
        // Arrange
        Stored(_source);

        // Act
        var result = await Post();

        // Assert
        result.Status.Should().Be(PodcastMergeEnqueueStatus.Queued);
        _sent.Single().MergeId.Should().Be(result.MergeId!.Value);
        (await _jobs.Get(result.MergeId!.Value))!.Phase.Should().Be(ParentMergeJobPhase.Queued);
        _mergeLocks.Acquisitions.Should().Equal(new[] {_target.Id, _source.Id}.Order());
        NothingWasWritten();
    }

    [Fact(DisplayName = "A merge that cannot be queued is marked Failed and releases both podcasts.")]
    public async Task queue_failure_releases_the_claim()
    {
        // Arrange
        _queue
            .Setup(x => x.EnqueueAsync(It.IsAny<PodcastMergeQueueMessage>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException());

        // Act
        var result = await Post();

        // Assert
        result.Status.Should().Be(PodcastMergeEnqueueStatus.Failed);
        _mergeLocks.IsHeld(_target.Id).Should().BeFalse();
        _mergeLocks.IsHeld(_source.Id).Should().BeFalse();
    }

    [Fact(DisplayName =
        "A merge moves unmatched episodes, folds matched ones into the target with their links, subjects and post state, then removes the source and records where it went.")]
    public async Task merge_moves_merges_and_removes_the_source()
    {
        // Arrange
        var alone = Stored(_source);
        var hidden = Stored(_source, e => e.Removed = true);
        var appleId = _fixture.CreateAppleId();
        var subject = _fixture.CreateShortTitle();
        var (from, into) = Duplicate(e =>
        {
            e.Ids = new EpisodeIds {Apple = appleId};
            e.Subjects = [subject];
            e.Posted = true;
        });

        // Act
        var job = await PostAndWork();

        // Assert
        job.Phase.Should().Be(ParentMergeJobPhase.Completed);
        job.Moved.Should().Be(1);
        job.Merged.Should().Be(1);
        job.LeftBehind.Should().Be(1);
        _episodes.GetStored(alone.Id).PodcastId.Should().Be(_target.Id);
        (await _episodes.GetEpisode(_source.Id, alone.Id)).Should().BeNull();
        var kept = _episodes.GetStored(into.Id);
        kept.Ids!.Apple.Should().Be(appleId);
        kept.Subjects.Should().Contain(subject);
        kept.Posted.Should().BeTrue();
        (await _episodes.GetEpisode(_source.Id, from.Id)).Should().BeNull();
        _episodes.GetStored(hidden.Id).PodcastId.Should().Be(_source.Id);
        var removed = _podcasts.GetStored(_source.Id);
        removed.Removed.Should().BeTrue();
        removed.MergedInto.Should().Be(_target.Id);
        var outcome = (await _backups.Get(job.Id, from.Id))!.Outcome!;
        outcome.Action.Should().Be(ParentMergeAction.Merged);
        outcome.TargetItemId.Should().Be(into.Id);
        outcome.AddedSubjects.Should().Equal(subject);
        outcome.AddedServices.Should().Contain(ServiceKeys.Apple);
        _mergeLocks.IsHeld(_target.Id).Should().BeFalse();
        _mergeLocks.IsHeld(_source.Id).Should().BeFalse();
        _shortner.Verify(x => x.Redirect(It.IsAny<PodcastEpisode>(), It.IsAny<string>()), Times.Exactly(2));
    }

    [Fact(DisplayName =
        "Both podcasts, every episode to be moved or merged and every episode merged into are saved as they were before anything changes.")]
    public async Task every_touched_row_is_backed_up_as_it_was()
    {
        // Arrange
        var alone = Stored(_source);
        var (from, into) = Duplicate(e => e.Posted = true);

        // Act
        var job = await PostAndWork();

        // Assert
        var rows = await _backups.GetByMerge(job.Id).ToListAsync();
        rows.Select(x => x.Id).Should().BeEquivalentTo([_target.Id, _source.Id, alone.Id, from.Id, into.Id]);
        rows.Single(x => x.Id == into.Id).Document!.Value.Deserialize<Episode>()!.Posted.Should().BeFalse();
        rows.Single(x => x.Id == alone.Id).Document!.Value.Deserialize<Episode>()!.PodcastId.Should().Be(_source.Id);
    }

    [Fact(DisplayName = "When the backup does not read back, the merge does not start: nothing is written.")]
    public async Task unreadable_backup_stops_before_the_first_write()
    {
        // Arrange
        var alone = Stored(_source);
        _backups.OnRead = row => row.Id == alone.Id ? null : row;

        // Act
        var job = await PostAndWork();

        // Assert
        job.Phase.Should().Be(ParentMergeJobPhase.Failed);
        NothingWasWritten();
    }

    [Fact(DisplayName = "A search write that fails stops the merge before the source row is deleted.")]
    public async Task search_failure_keeps_the_source_row()
    {
        // Arrange
        var alone = Stored(_source);
        _searchWorks = false;

        // Act
        var job = await PostAndWork();

        // Assert
        job.Phase.Should().Be(ParentMergeJobPhase.Failed);
        (await _episodes.GetEpisode(_source.Id, alone.Id)).Should().NotBeNull();
        _podcasts.GetStored(_source.Id).Removed.Should().NotBe(true);
    }

    [Fact(DisplayName = "Sending a stopped merge again finishes it: an episode already saved under the target is moved, not merged into itself.")]
    public async Task resending_finishes_a_stopped_merge()
    {
        // Arrange
        var alone = Stored(_source);
        _searchWorks = false;
        await PostAndWork();
        _searchWorks = true;

        // Act
        var job = await PostAndWork();

        // Assert
        job.Phase.Should().Be(ParentMergeJobPhase.Completed);
        (await _episodes.GetEpisode(_source.Id, alone.Id)).Should().BeNull();
        _episodes.GetStored(alone.Id).PodcastId.Should().Be(_target.Id);
    }

    [Fact(DisplayName =
        "A restarted job follows the plan saved with its backup, even where the preview would now say otherwise.")]
    public async Task restart_follows_the_saved_plan()
    {
        // Arrange: stop after the target was written, then leave the job as a dead worker would.
        var (from, into) = Duplicate(e => e.Posted = true);
        _searchWorks = false;
        var stopped = await PostAndWork();
        stopped.Phase = ParentMergeJobPhase.Running;
        await _jobs.Save(stopped);
        _matches[from.Id] = new EpisodeMatchLookup(null, true);
        _searchWorks = true;

        // Act
        await Work(stopped.Id);

        // Assert
        (await _jobs.Get(stopped.Id))!.Phase.Should().Be(ParentMergeJobPhase.Completed);
        (await _episodes.GetEpisode(_source.Id, from.Id)).Should().BeNull();
        _episodes.GetStored(into.Id).Posted.Should().BeTrue();
    }

    [Fact(DisplayName =
        "An episode that arrives on the source while the merge runs stops it as Incomplete and the source is not removed.")]
    public async Task late_arrival_is_incomplete()
    {
        // Arrange
        Stored(_source);
        var added = false;
        _episodes.BeforeDelete = (_, _) =>
        {
            if (!added)
            {
                added = true;
                Stored(_source);
            }
        };

        // Act
        var job = await PostAndWork();

        // Assert
        job.Phase.Should().Be(ParentMergeJobPhase.Incomplete);
        _podcasts.GetStored(_source.Id).Removed.Should().NotBe(true);
    }

    [Fact(DisplayName = "A merge whose claim another holder takes stops writing.")]
    public async Task lost_claim_stops_writing()
    {
        // Arrange
        Stored(_source);
        Stored(_source);
        _episodes.BeforeDelete = (_, _) =>
            _mergeLocks.Steal(_source.Id, _fixture.CreateGuid(), TimeProvider.System.GetUtcNow().UtcDateTime);

        // Act
        var job = await PostAndWork();

        // Assert
        job.Phase.Should().Be(ParentMergeJobPhase.Running);
        _episodes.SavedEpisodes.Should().HaveCount(1);
        _podcasts.SavedPodcasts.Should().BeEmpty();
    }

    [Fact(DisplayName = "A merge does not start while either podcast is being indexed.")]
    public async Task indexing_in_progress_fails_the_job()
    {
        // Arrange
        Stored(_source);
        _indexingLocks.SeedMarker(_source.Id, TimeProvider.System.GetUtcNow().UtcDateTime);

        // Act
        var job = await PostAndWork();

        // Assert
        job.Phase.Should().Be(ParentMergeJobPhase.Failed);
        NothingWasWritten();
        _mergeLocks.IsHeld(_source.Id).Should().BeFalse();
    }

    /// <summary>A merge that stopped on a failed search write, leaving the episode under both podcasts.</summary>
    private async Task<ParentMergeJob> StoppedMerge()
    {
        _searchWorks = false;
        var job = await PostAndWork();
        _searchWorks = true;
        return job;
    }

    private async Task Edit(Guid podcastId, Guid episodeId, Action<Episode> edit)
    {
        var episode = (await _episodes.GetEpisode(podcastId, episodeId))!;
        edit(episode);
        _episodes.Seed(episode);
    }

    private void DuringSearchUpload(Func<Task> happens)
    {
        var done = false;
        _search
            .Setup(x => x.UploadAsync(It.IsAny<IReadOnlyList<EpisodeSearchRecord>>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                if (!done)
                {
                    done = true;
                    await happens();
                }

                return true;
            });
    }

    [Theory(DisplayName =
        "A post made on a source episode after a merge stopped is carried to the target before the source row is deleted.")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task post_on_the_source_row_after_a_stopped_merge_is_carried(bool duplicate)
    {
        // Arrange
        var (episodeId, keptId) = duplicate ? Ids(Duplicate()) : Same(Stored(_source));
        await StoppedMerge();
        var tweet = _fixture.CreateShortTitle();
        await Edit(_source.Id, episodeId, e =>
        {
            e.Posted = true;
            e.TweetPost = tweet;
        });

        // Act
        var job = await PostAndWork();

        // Assert
        job.Phase.Should().Be(ParentMergeJobPhase.Completed);
        var kept = (await _episodes.GetEpisode(_target.Id, keptId))!;
        kept.Posted.Should().BeTrue();
        kept.TweetPost.Should().Be(tweet);
        (await _episodes.GetEpisode(_source.Id, episodeId)).Should().BeNull();
    }

    private static (Guid, Guid) Ids((Episode From, Episode Into) pair) => (pair.From.Id, pair.Into.Id);

    private static (Guid, Guid) Same(Episode episode) => (episode.Id, episode.Id);

    [Fact(DisplayName =
        "A source episode edited after a merge stopped is not deleted: the merge stops with both copies kept.")]
    public async Task source_edit_after_a_stopped_merge_stops_the_resend()
    {
        // Arrange
        var alone = Stored(_source);
        await StoppedMerge();
        await Edit(_source.Id, alone.Id, e => e.Title = _fixture.CreateShortTitle());

        // Act
        var job = await PostAndWork();

        // Assert
        job.Phase.Should().Be(ParentMergeJobPhase.Failed);
        job.FailureReason.Should().Contain(alone.Id.ToString());
        (await _episodes.GetEpisode(_source.Id, alone.Id)).Should().NotBeNull();
    }

    [Theory(DisplayName =
        "A post or edit on a source episode while search is being written reaches the target before the source row is deleted.")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task change_during_the_run_reaches_the_target(bool edited)
    {
        // Arrange
        var alone = Stored(_source);
        var title = edited ? _fixture.CreateShortTitle() : alone.Title;
        DuringSearchUpload(() => Edit(_source.Id, alone.Id, e =>
        {
            e.Posted = true;
            e.Title = title;
        }));

        // Act
        var job = await PostAndWork();

        // Assert
        job.Phase.Should().Be(ParentMergeJobPhase.Completed);
        var kept = _episodes.GetStored(alone.Id);
        kept.PodcastId.Should().Be(_target.Id);
        kept.Posted.Should().BeTrue();
        kept.Title.Should().Be(title);
    }

    [Fact(DisplayName = "A source episode edited while it is being merged into another is not deleted.")]
    public async Task edit_during_a_merge_keeps_the_source_row()
    {
        // Arrange
        var (from, _) = Duplicate();
        DuringSearchUpload(() => Edit(_source.Id, from.Id, e => e.Title = _fixture.CreateShortTitle()));

        // Act
        var job = await PostAndWork();

        // Assert
        job.Phase.Should().Be(ParentMergeJobPhase.Failed);
        (await _episodes.GetEpisode(_source.Id, from.Id)).Should().NotBeNull();
    }

    [Theory(DisplayName =
        "A post that lands on a source episode after its last read stops the merge with both rows kept, and the merge " +
        "sent again carries the post before the source row is deleted.")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task post_between_the_last_read_and_the_delete_is_not_lost(bool merged)
    {
        // Arrange
        var (from, into) = merged ? Ids(Duplicate()) : Same(Stored(_source));
        BeforeTheSourceRowIsDeleted(from, e => e.Posted = true);

        // Act
        var first = await PostAndWork();
        var keptSource = await _episodes.GetEpisode(_source.Id, from);
        var keptTarget = await _episodes.GetEpisode(_target.Id, into);
        var second = await PostAndWork();

        // Assert
        first.Phase.Should().Be(ParentMergeJobPhase.Failed);
        keptSource!.Posted.Should().BeTrue();
        keptTarget.Should().NotBeNull();
        second.Phase.Should().Be(ParentMergeJobPhase.Completed);
        (await _episodes.GetEpisode(_source.Id, from)).Should().BeNull();
        (await _episodes.GetEpisode(_target.Id, into))!.Posted.Should().BeTrue();
    }

    [Theory(DisplayName =
        "An edit that lands on a source episode after its last read is not deleted: the merge stops with both rows kept.")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task edit_between_the_last_read_and_the_delete_is_not_lost(bool merged)
    {
        // Arrange
        var (from, into) = merged ? Ids(Duplicate()) : Same(Stored(_source));
        var title = _fixture.CreateShortTitle();
        BeforeTheSourceRowIsDeleted(from, e => e.Title = title);

        // Act
        var job = await PostAndWork();

        // Assert
        job.Phase.Should().Be(ParentMergeJobPhase.Failed);
        (await _episodes.GetEpisode(_source.Id, from))!.Title.Should().Be(title);
        (await _episodes.GetEpisode(_target.Id, into)).Should().NotBeNull();
    }

    private void BeforeTheSourceRowIsDeleted(Guid episodeId, Action<Episode> happens)
    {
        var done = false;
        _episodes.BeforeDelete = (podcastId, id) =>
        {
            if (!done && podcastId == _source.Id && id == episodeId)
            {
                done = true;
                Edit(podcastId, id, happens).GetAwaiter().GetResult();
            }
        };
    }

    [Fact(DisplayName =
        "A target copy removed after a merge stopped is backed up and kept out of search, and the source row is deleted.")]
    public async Task removed_target_copy_is_not_put_back_in_search()
    {
        // Arrange
        var alone = Stored(_source);
        await StoppedMerge();
        await Edit(_target.Id, alone.Id, e => e.Removed = true);
        _search.Invocations.Clear();

        // Act
        var job = await PostAndWork();

        // Assert
        job.Phase.Should().Be(ParentMergeJobPhase.Completed);
        _search.Verify(
            x => x.UploadAsync(It.IsAny<IReadOnlyList<EpisodeSearchRecord>>(), It.IsAny<CancellationToken>()),
            Times.Never);
        (await _backups.GetByMerge(job.Id).ToListAsync())
            .Should().ContainSingle(x => x.Kind == ParentMergeBackupKind.TargetCopy)
            .Which.OwnerId.Should().Be(_target.Id);
        (await _episodes.GetEpisode(_source.Id, alone.Id)).Should().BeNull();
    }

    [Theory(DisplayName =
        "A redelivered merge writes nothing once a later merge has removed or redirected either podcast.")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task redelivery_rechecks_the_podcasts(bool targetChanged)
    {
        // Arrange
        var alone = Stored(_source);
        var stopped = await StoppedMerge();
        stopped.Phase = ParentMergeJobPhase.Running;
        await _jobs.Save(stopped);
        var changed = _podcasts.GetStored(targetChanged ? _target.Id : _source.Id);
        changed.Removed = true;
        changed.MergedInto = _fixture.CreateGuid();
        _podcasts.Seed(changed);

        // Act
        await Work(stopped.Id);

        // Assert
        (await _jobs.Get(stopped.Id))!.Phase.Should().Be(ParentMergeJobPhase.Failed);
        (await _episodes.GetEpisode(_source.Id, alone.Id)).Should().NotBeNull();
        _podcasts.SavedPodcasts.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A merged episode's extra YouTube uploads and guests are carried to the target and recorded for undo.")]
    public async Task extra_uploads_and_guests_are_carried()
    {
        // Arrange
        var videoId = _fixture.CreateYouTubeId();
        var guest = _fixture.CreateShortTitle();
        var (from, into) = Duplicate(e =>
        {
            e.AdditionalYouTube =
                [new YouTubeAlternate {YouTubeId = videoId, Url = _fixture.DefaultYouTubeUrl(videoId)}];
            e.Guests = [guest];
        });

        // Act
        var job = await PostAndWork();

        // Assert
        var kept = _episodes.GetStored(into.Id);
        kept.AdditionalYouTube.Should().ContainSingle().Which.YouTubeId.Should().Be(videoId);
        kept.Guests.Should().Equal(guest);
        var outcome = (await _backups.Get(job.Id, from.Id))!.Outcome!;
        outcome.AddedAlternates.Should().Equal(videoId);
        outcome.AddedGuests.Should().Equal(guest);
    }

    [Fact(DisplayName =
        "A job run again keeps the version it first recorded, so a target edited in between is left alone by undo.")]
    public async Task rerun_keeps_the_recorded_version()
    {
        // Arrange
        var (from, _) = Duplicate(e => e.Posted = true);
        var stopped = await StoppedMerge();
        var first = (await _backups.Get(stopped.Id, from.Id))!.Outcome!.ETagAfter;
        stopped.Phase = ParentMergeJobPhase.Running;
        await _jobs.Save(stopped);
        _episodes.NextETag = _fixture.CreateShortTitle();

        // Act
        await Work(stopped.Id);

        // Assert
        (await _backups.Get(stopped.Id, from.Id))!.Outcome!.ETagAfter.Should().Be(first);
    }

    [Fact(DisplayName = "A completed merge redirects the source podcast's pages to the target's.")]
    public async Task source_pages_redirect_to_the_target()
    {
        // Arrange
        Stored(_source);

        // Act
        var job = await PostAndWork();

        // Assert
        job.Phase.Should().Be(ParentMergeJobPhase.Completed);
        _redirects.Verify(
            x => x.CreatePodcastRedirect(new PodcastRedirect(_source.Name, _target.Name)), Times.Once);
    }

    [Theory(DisplayName =
        "No page redirect is written when the two share a name, or another podcast keeps the source's name.")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task shared_name_is_not_redirected(bool sharedWithTarget)
    {
        // Arrange
        if (sharedWithTarget)
        {
            _source.Name = _target.Name;
            _podcasts.Seed(_source);
        }
        else
        {
            var other = Podcast();
            other.Name = _source.Name;
            _podcasts.Seed(other);
        }

        // Act
        var job = await PostAndWork();

        // Assert
        job.Phase.Should().Be(ParentMergeJobPhase.Completed);
        _redirects.Verify(x => x.CreatePodcastRedirect(It.IsAny<PodcastRedirect>()), Times.Never);
    }

    [Fact(DisplayName = "A merge whose redirect would loop is refused before any write.")]
    public async Task unsafe_redirect_refuses_the_merge()
    {
        // Arrange
        Stored(_source);
        _redirects.Setup(x => x.IsPodcastRedirectSafe(It.IsAny<PodcastRedirect>())).ReturnsAsync(false);

        // Act
        var job = await PostAndWork();

        // Assert
        job.Phase.Should().Be(ParentMergeJobPhase.Failed);
        NothingWasWritten();
    }

    [Fact(DisplayName =
        "A redirect that cannot be written leaves the source in place, and sending the merge again writes it.")]
    public async Task failed_redirect_is_retried()
    {
        // Arrange
        Stored(_source);
        _redirects
            .SetupSequence(x => x.CreatePodcastRedirect(It.IsAny<PodcastRedirect>()))
            .ThrowsAsync(new InvalidOperationException())
            .ReturnsAsync(true);
        var failed = await PostAndWork();
        var sourceRemoved = _podcasts.GetStored(_source.Id).Removed;

        // Act
        var job = await PostAndWork();

        // Assert
        failed.Phase.Should().Be(ParentMergeJobPhase.Failed);
        sourceRemoved.Should().NotBe(true);
        job.Phase.Should().Be(ParentMergeJobPhase.Completed);
        _podcasts.GetStored(_source.Id).Removed.Should().BeTrue();
    }

    [Fact(DisplayName = "A merge status is read only under its own target podcast.")]
    public async Task status_belongs_to_its_target()
    {
        // Arrange
        var accepted = await Post();
        var service = new PodcastMergeStatusService(_jobs);

        // Act
        var own = await service.GetAsync(new PodcastMergeStatusQuery(_target.Id, accepted.MergeId!.Value));
        var other = await service.GetAsync(new PodcastMergeStatusQuery(_source.Id, accepted.MergeId!.Value));

        // Assert
        own!.State.Should().Be(nameof(ParentMergeJobPhase.Queued));
        other.Should().BeNull();
    }

    [Fact(DisplayName = "A podcast that a merge holds cannot be moved to another kind.")]
    public async Task kind_transfer_refuses_a_merging_podcast()
    {
        // Arrange
        await Post();
        var service = new PodcastKindTransferEnqueueService(
            _podcasts, _kindLocks, _kindJobs.Object, _mocker.GetMock<IPodcastKindTransferQueue>().Object,
            _mergeLocks, TimeProvider.System, NullLogger<PodcastKindTransferEnqueueService>.Instance);

        // Act
        var result = await service.EnqueueAsync(
            _source.Id,
            new PodcastKindTransferRequest {TargetKind = CatalogueParentKind.TvShow},
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(PodcastKindTransferEnqueueStatus.AlreadyRunning);
    }

    [Fact(DisplayName = "The merge status path reaches the status route even when the catch-all takes it.")]
    public void catch_all_hands_on_the_status_path()
    {
        // Arrange
        var mergeId = _fixture.CreateGuid();

        // Act
        var resolution = PodcastGetRouteResolver.ForCatchAll($"{_target.Id}/merge/{mergeId}");

        // Assert
        resolution.ContinuesAs.Should().Be(PodcastGetContinuation.MergeStatus);
        resolution.MergeStatusQuery.Should().Be(new PodcastMergeStatusQuery(_target.Id, mergeId));
    }

    [Fact(DisplayName =
        "A merged episode takes its audit log to the target (#2194).")]
    public async Task moved_episode_keeps_its_audit_log()
    {
        // Arrange
        List<AuditRecord> earlier = [new AuditRecord { At = DateTime.UtcNow.AddDays(-1), Op = "update" }];
        var episode = Stored(_source, e => e.AuditLog = earlier);

        // Act
        var job = await PostAndWork();

        // Assert
        job.Phase.Should().Be(ParentMergeJobPhase.Completed);
        var moved = _episodes.GetStored(episode.Id);
        moved.MovedFrom.Should().NotBeNull();
        moved.MovedFrom!.Log.Should().BeEquivalentTo(earlier);
        moved.MovedFrom.FromParentId.Should().Be(_source.Id);
    }

    [Fact(DisplayName =
        "With the audit writer on the two copies\u0027 logs differ; sending a stopped merge again still finishes it (#2194).")]
    public async Task differing_logs_do_not_stop_a_resend()
    {
        // Arrange
        var episode = Stored(_source, e => e.AuditLog = [new AuditRecord { At = DateTime.UtcNow.AddDays(-1), Op = "update" }]);
        await StoppedMerge();
        await Edit(_target.Id, episode.Id, e => e.AuditLog =
            [..e.AuditLog!, new AuditRecord { At = DateTime.UtcNow, Op = "moved-in" }]);

        // Act
        var job = await PostAndWork();

        // Assert
        job.Phase.Should().Be(ParentMergeJobPhase.Completed);
        (await _episodes.GetEpisode(_source.Id, episode.Id)).Should().BeNull();
        _episodes.GetStored(episode.Id).AuditLog.Should().HaveCount(2);
    }

    [Fact(DisplayName = "Merging keeps a 'keep as podcast' answer on the episode that survives (#2195).")]
    public async Task keep_as_podcast_goes_with_the_episode()
    {
        // Arrange
        var (_, into) = Duplicate(from: x => x.KeepAsPodcast = true, into: x => x.KeepAsPodcast = false);

        // Act
        await PostAndWork();

        // Assert
        (await _episodes.GetEpisode(_target.Id, into.Id))!.KeepAsPodcast.Should().BeTrue();
    }
}
