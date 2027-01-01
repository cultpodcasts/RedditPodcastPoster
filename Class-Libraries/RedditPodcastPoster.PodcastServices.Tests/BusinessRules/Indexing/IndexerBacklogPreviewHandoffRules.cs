using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Indexing.Models;
using RedditPodcastPoster.Indexing.Services;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.People.Enrichers;
using RedditPodcastPoster.People.Models;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.Abstractions.Updaters;
using RedditPodcastPoster.PodcastServices.Updaters;
using RedditPodcastPoster.Subjects.Enrichers;
using RedditPodcastPoster.Subjects.Factories;
using RedditPodcastPoster.Subjects.Models;

namespace RedditPodcastPoster.PodcastServices.Tests.BusinessRules.Indexing;

/// <summary>
/// #1656 / #1655: the confirm of a podcast backlog index re-walked the whole catalogue, which for a large catalogue is
/// slower than the 150s on-demand budget, so the run was cancelled and the curator saw only a generic error. The preview
/// now keeps the episodes it found; the confirm saves exactly that set. These rules pin the keep, the take, the single
/// use, the fallbacks and the budget cut.
/// </summary>
public class IndexerBacklogPreviewHandoffRules
{
    private static readonly DateTime ReleasedSince = DomainTestFixture.UtcDateDaysAgo(60);

    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);
    private readonly RecordingLogger<Indexer> _logger = new();
    private readonly PodcastUpdateBudgetOptions _budget = new();
    private readonly InMemoryIndexPreviewHandoffStore _handoffs = new();
    private readonly Podcast _podcast;
    private readonly Episode _previewed;
    private IndexingContext? _updateContext;
    private Func<Task<IndexPodcastResult>> _update;

    public IndexerBacklogPreviewHandoffRules()
    {
        var podcastRepository = new InMemoryPodcastRepository();
        _podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        _podcast.IndexAllEpisodes = true;
        podcastRepository.Seed(_podcast);
        _previewed = _fixture.CreateSpotifyCatalogueEpisode(b => b.WithDuration(_fixture.CreateDuration()));
        _previewed.PodcastId = _podcast.Id;
        _update = () => Task.FromResult(Result());

        _mocker.Use<IPodcastRepository>(podcastRepository);
        _mocker.Use<IEpisodeRepository>(new InMemoryEpisodeRepository());
        _mocker.Use<IParentIndexingLockStore>(new InMemoryParentIndexingLockStore());
        _mocker.Use<IIndexPreviewHandoffStore>(_handoffs);
        _mocker.Use<TimeProvider>(_time);
        _mocker.Use<ILogger<Indexer>>(_logger);
        _mocker.Use<IOptions<PodcastUpdateBudgetOptions>>(Options.Create(_budget));

        _mocker.GetMock<IPodcastUpdater>()
            .Setup(x => x.Update(It.IsAny<Podcast>(), It.IsAny<bool>(), It.IsAny<IndexingContext>()))
            .Callback<Podcast, bool, IndexingContext>((_, _, context) => _updateContext = context)
            .Returns(() => _update());
        _mocker.GetMock<IPodcastUpdater>()
            .Setup(x => x.Preview(It.IsAny<Podcast>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync(() => new IndexPreviewResult(1, 0, [_previewed]));
        _mocker.GetMock<ISubjectEnricher>()
            .Setup(x => x.EnrichSubjects(It.IsAny<Episode>(), It.IsAny<SubjectEnrichmentOptions?>()))
            .ReturnsAsync(new EnrichSubjectsResult([], []));
        _mocker.GetMock<IEpisodeGuestEnricher>()
            .Setup(x => x.EnrichGuests(It.IsAny<Episode>(), It.IsAny<GuestEnrichmentOptions?>()))
            .ReturnsAsync(new EnrichGuestsResult([], []));
        _mocker.GetMock<ISubjectEnrichmentOptionsFactory>()
            .Setup(x => x.CreateAsync(It.IsAny<PodcastBase>(), It.IsAny<Episode?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SubjectEnrichmentOptions(null, null, null, string.Empty));
    }

    private IndexingContext BacklogContext => new(ReleasedSince) { UseBacklogPreviewHandoff = true };

    private IndexingContext ConfirmPreviewContext =>
        BacklogContext with { RequireBacklogPreviewHandoff = true };

    [Fact(DisplayName =
        "A backlog preview keeps the episodes it found for the confirm and reports when they expire, because the confirm must be able to save them without walking the catalogue again.")]
    public async Task backlog_preview_keeps_its_episodes_for_the_confirm()
    {
        // Arrange
        var sut = _mocker.CreateInstance<Indexer>();

        // Act
        var response = await sut.Preview(_podcast.Name, BacklogContext).WaitAsync(TimeSpan.FromSeconds(10));
        var kept = await _handoffs.TryGet(_podcast.Id, _time.GetUtcNow().UtcDateTime);

        // Assert
        response.IndexStatus.Should().Be(IndexStatus.Performed);
        response.HandoffExpiresUtc.Should().Be(
            _time.GetUtcNow().UtcDateTime.AddSeconds(IndexPreviewHandoff.LifetimeSeconds));
        kept.Should().NotBeNull();
        kept!.Episodes.Select(x => x.Id).Should().Equal(_previewed.Id);
        kept.NewEpisodeCount.Should().Be(1);
    }

    [Fact(DisplayName =
        "A preview that is not a backlog preview keeps nothing, because only the backlog confirm reads a hand-off.")]
    public async Task preview_without_the_handoff_policy_keeps_nothing()
    {
        // Arrange
        var sut = _mocker.CreateInstance<Indexer>();

        // Act
        var response = await sut.Preview(_podcast.Name, new IndexingContext(ReleasedSince))
            .WaitAsync(TimeSpan.FromSeconds(10));

        // Assert
        response.HandoffExpiresUtc.Should().BeNull();
        _handoffs.Contains(_podcast.Id).Should().BeFalse();
    }

    [Fact(DisplayName =
        "A backlog preview whose hand-off cannot be kept still answers its count, with no expiry, and logs why, because a storage failure must not fail the count the curator asked for; the confirm then discovers for itself.")]
    public async Task preview_still_counts_when_the_handoff_cannot_be_kept()
    {
        // Arrange
        _handoffs.SaveError = new InvalidOperationException(_fixture.Create<string>());
        var sut = _mocker.CreateInstance<Indexer>();

        // Act
        var response = await sut.Preview(_podcast.Name, BacklogContext).WaitAsync(TimeSpan.FromSeconds(10));

        // Assert
        response.IndexStatus.Should().Be(IndexStatus.Performed);
        response.NewEpisodeCount.Should().Be(1);
        response.HandoffExpiresUtc.Should().BeNull();
        _logger.Entries.Should().Contain(entry =>
            entry.Message.StartsWith(Indexer.PreviewHandoffSaveFailedMessagePrefix));
    }

    [Fact(DisplayName =
        "A backlog preview whose hand-off save stalls past the best-effort timeout cancels the write, still answers its count, and does not turn the preview into a 504.")]
    public async Task preview_still_counts_when_saving_the_handoff_times_out()
    {
        // Arrange
        var saveStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _handoffs.OnSave = async ct =>
        {
            saveStarted.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
        };
        var sut = _mocker.CreateInstance<Indexer>();

        // Act
        var previewTask = sut.Preview(_podcast.Name, BacklogContext);
        await saveStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        _time.Advance(Indexer.HandoffBestEffortTimeout);
        var response = await previewTask.WaitAsync(TimeSpan.FromSeconds(10));

        // Assert
        response.IndexStatus.Should().Be(IndexStatus.Performed);
        response.NewEpisodeCount.Should().Be(1);
        response.HandoffExpiresUtc.Should().BeNull();
        _logger.Entries.Should().Contain(entry =>
            entry.Message.StartsWith(Indexer.PreviewHandoffSaveFailedMessagePrefix));
    }

    [Fact(DisplayName =
        "A backlog confirm that finds a live preview hands exactly those episodes to the update, answers that it used the preview, and discards the hand-off, because one preview feeds one confirm and the walk is skipped.")]
    public async Task confirm_with_a_live_preview_saves_its_episodes_and_uses_the_preview_once()
    {
        // Arrange
        await _handoffs.Save(_podcast.Id, [_previewed], 1, 0, _time.GetUtcNow().UtcDateTime);
        var sut = _mocker.CreateInstance<Indexer>();

        // Act
        var response = await sut.Index(_podcast.Id, BacklogContext).WaitAsync(TimeSpan.FromSeconds(10));

        // Assert
        response.IndexStatus.Should().Be(IndexStatus.Performed);
        response.UsedPreviewHandoff.Should().BeTrue();
        _updateContext!.PreviewedEpisodes.Should().NotBeNull();
        _updateContext.PreviewedEpisodes!.Select(x => x.Id).Should().Equal(_previewed.Id);
        _handoffs.Contains(_podcast.Id).Should().BeFalse();
    }

    [Fact(DisplayName =
        "A backlog confirm only discards the preview attempt it actually used, leaving a newer preview saved while the confirm was running intact.")]
    public async Task confirm_does_not_discard_a_newer_preview_saved_while_it_was_running()
    {
        // Arrange
        await _handoffs.Save(_podcast.Id, [_previewed], 1, 0, _time.GetUtcNow().UtcDateTime);
        var newer = _fixture.CreateSpotifyCatalogueEpisode(b => b.WithDuration(_fixture.CreateDuration()));
        _update = async () =>
        {
            await _handoffs.Save(_podcast.Id, [newer], 1, 0, _time.GetUtcNow().UtcDateTime.AddSeconds(1));
            return Result();
        };
        var sut = _mocker.CreateInstance<Indexer>();

        // Act
        var response = await sut.Index(_podcast.Id, BacklogContext).WaitAsync(TimeSpan.FromSeconds(10));
        var remaining = await _handoffs.TryGet(_podcast.Id, _time.GetUtcNow().UtcDateTime.AddSeconds(2));

        // Assert
        response.IndexStatus.Should().Be(IndexStatus.Performed);
        remaining.Should().NotBeNull();
        remaining!.Episodes.Select(x => x.Id).Should().Equal(newer.Id);
    }

    [Fact(DisplayName =
        "A backlog confirm whose hand-off discard stalls past the best-effort timeout cancels the delete and still answers Performed, because the index itself already succeeded.")]
    public async Task confirm_still_succeeds_when_discarding_the_handoff_times_out()
    {
        // Arrange
        await _handoffs.Save(_podcast.Id, [_previewed], 1, 0, _time.GetUtcNow().UtcDateTime);
        var deleteStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _handoffs.OnDelete = async ct =>
        {
            deleteStarted.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
        };
        var sut = _mocker.CreateInstance<Indexer>();

        // Act
        var run = sut.Index(_podcast.Id, BacklogContext);
        await deleteStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        _time.Advance(Indexer.HandoffBestEffortTimeout);
        var response = await run.WaitAsync(TimeSpan.FromSeconds(10));

        // Assert
        response.IndexStatus.Should().Be(IndexStatus.Performed);
        response.UsedPreviewHandoff.Should().BeTrue();
    }

    [Fact(DisplayName =
        "A backlog confirm whose hand-off read hits the on-demand budget cancels the read and returns TimedOut, because reading chunks must honour budgetCts.")]
    public async Task confirm_returns_timed_out_when_budget_expires_while_reading_handoff()
    {
        // Arrange
        await _handoffs.Save(_podcast.Id, [_previewed], 1, 0, _time.GetUtcNow().UtcDateTime);
        var readStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _handoffs.OnTryGet = async ct =>
        {
            readStarted.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
        };
        var sut = _mocker.CreateInstance<Indexer>();

        // Act
        var run = sut.Index(_podcast.Id, BacklogContext);
        await readStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        _time.Advance(_budget.OnDemandBudget);
        var response = await run.WaitAsync(TimeSpan.FromSeconds(10));

        // Assert
        response.IndexStatus.Should().Be(IndexStatus.TimedOut);
        response.UsedPreviewHandoff.Should().BeFalse();
        _logger.Entries.Should().Contain(entry =>
            entry.Message.StartsWith(Indexer.BudgetExceededMessagePrefix));
        _logger.Entries.Should().NotContain(entry =>
            entry.Message.StartsWith(Indexer.PreviewHandoffMissingMessagePrefix));
    }

    [Fact(DisplayName =
        "A backlog confirm with no preview discovers for itself, says so in the log, and answers that it did not use a preview, because a direct confirm must still work.")]
    public async Task confirm_without_a_preview_discovers()
    {
        // Arrange
        var sut = _mocker.CreateInstance<Indexer>();

        // Act
        var response = await sut.Index(_podcast.Id, BacklogContext).WaitAsync(TimeSpan.FromSeconds(10));

        // Assert
        response.IndexStatus.Should().Be(IndexStatus.Performed);
        response.UsedPreviewHandoff.Should().BeFalse();
        _updateContext!.PreviewedEpisodes.Should().BeNull();
        _logger.Entries.Should().Contain(entry =>
            entry.Message.StartsWith(Indexer.PreviewHandoffMissingMessagePrefix));
    }

    [Fact(DisplayName =
        "A backlog confirm run after the preview's hand-off expired discovers for itself, because an old snapshot must not be mistaken for the catalogue's current state.")]
    public async Task confirm_after_the_preview_expired_discovers()
    {
        // Arrange
        await _handoffs.Save(_podcast.Id, [_previewed], 1, 0, _time.GetUtcNow().UtcDateTime);
        _time.Advance(TimeSpan.FromSeconds(IndexPreviewHandoff.LifetimeSeconds + 1));
        var sut = _mocker.CreateInstance<Indexer>();

        // Act
        var response = await sut.Index(_podcast.Id, BacklogContext).WaitAsync(TimeSpan.FromSeconds(10));

        // Assert
        response.UsedPreviewHandoff.Should().BeFalse();
        _updateContext!.PreviewedEpisodes.Should().BeNull();
    }

    [Fact(DisplayName =
        "A backlog confirm whose hand-off cannot be read discovers for itself instead of failing, because the preview is an accelerator, not a requirement.")]
    public async Task confirm_whose_handoff_cannot_be_read_discovers()
    {
        // Arrange
        await _handoffs.Save(_podcast.Id, [_previewed], 1, 0, _time.GetUtcNow().UtcDateTime);
        _handoffs.GetError = new InvalidOperationException(_fixture.Create<string>());
        var sut = _mocker.CreateInstance<Indexer>();

        // Act
        var response = await sut.Index(_podcast.Id, BacklogContext).WaitAsync(TimeSpan.FromSeconds(10));

        // Assert
        response.IndexStatus.Should().Be(IndexStatus.Performed);
        response.UsedPreviewHandoff.Should().BeFalse();
        _updateContext!.PreviewedEpisodes.Should().BeNull();
    }

    [Fact(DisplayName =
        "An index that is not a backlog confirm never reads the hand-off, because the hourly and hub indexes must discover for themselves.")]
    public async Task index_without_the_handoff_policy_ignores_a_kept_preview()
    {
        // Arrange
        await _handoffs.Save(_podcast.Id, [_previewed], 1, 0, _time.GetUtcNow().UtcDateTime);
        var sut = _mocker.CreateInstance<Indexer>();

        // Act
        var response = await sut.Index(_podcast.Id, new IndexingContext(ReleasedSince))
            .WaitAsync(TimeSpan.FromSeconds(10));

        // Assert
        response.UsedPreviewHandoff.Should().BeFalse();
        _updateContext!.PreviewedEpisodes.Should().BeNull();
        _handoffs.Contains(_podcast.Id).Should().BeTrue();
    }

    [Fact(DisplayName =
        "When a backlog confirm's update is cut by the on-demand budget, the answer is TimedOut and the preview's hand-off is kept, because the curator can confirm again within the window without a new walk.")]
    public async Task confirm_cut_by_the_budget_keeps_the_handoff_for_a_retry()
    {
        // Arrange
        await _handoffs.Save(_podcast.Id, [_previewed], 1, 0, _time.GetUtcNow().UtcDateTime);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _update = async () =>
        {
            var token = PodcastRunScope.Current.CancellationToken;
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return Result();
        };
        var sut = _mocker.CreateInstance<Indexer>();

        // Act
        var run = sut.Index(_podcast.Id, BacklogContext);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        _time.Advance(_budget.OnDemandBudget);
        var response = await run.WaitAsync(TimeSpan.FromSeconds(10));

        // Assert
        response.IndexStatus.Should().Be(IndexStatus.TimedOut);
        response.UsedPreviewHandoff.Should().BeFalse();
        _handoffs.Contains(_podcast.Id).Should().BeTrue();
        _logger.Entries.Should().ContainSingle(entry =>
            entry.Message.StartsWith(Indexer.BudgetExceededMessagePrefix));
    }

    [Fact(DisplayName =
        "A backlog confirm that requires a preview returns PreviewExpired, emits IndexerPreviewHandoffExpired at Warning, and never calls Update when the preview expired, because accepting after expiry must prompt the curator to count again instead of running a slow full catalogue walk.")]
    public async Task confirm_requiring_preview_after_expiry_returns_preview_expired_without_walking()
    {
        // Arrange
        await _handoffs.Save(_podcast.Id, [_previewed], 1, 0, _time.GetUtcNow().UtcDateTime);
        _time.Advance(TimeSpan.FromSeconds(IndexPreviewHandoff.LifetimeSeconds + 1));
        var sut = _mocker.CreateInstance<Indexer>();

        // Act
        var response = await sut.Index(_podcast.Id, ConfirmPreviewContext).WaitAsync(TimeSpan.FromSeconds(10));

        // Assert
        response.IndexStatus.Should().Be(IndexStatus.PreviewExpired);
        response.UsedPreviewHandoff.Should().BeFalse();
        response.UpdatedEpisodes.Should().BeNull();
        _mocker.GetMock<IPodcastUpdater>().Verify(
            x => x.Update(It.IsAny<Podcast>(), It.IsAny<bool>(), It.IsAny<IndexingContext>()),
            Times.Never);
        _logger.Entries.Should().Contain(entry =>
            entry.Level == LogLevel.Warning &&
            entry.Message.StartsWith(Indexer.PreviewHandoffExpiredMessagePrefix));
    }

    [Fact(DisplayName =
        "A backlog confirm that requires a preview returns PreviewExpired, emits IndexerPreviewHandoffExpired at Warning, and never calls Update when no hand-off exists, because a missing preview must not fall back to the slow full walk.")]
    public async Task confirm_requiring_preview_when_missing_returns_preview_expired_without_walking()
    {
        // Arrange
        var sut = _mocker.CreateInstance<Indexer>();

        // Act
        var response = await sut.Index(_podcast.Id, ConfirmPreviewContext).WaitAsync(TimeSpan.FromSeconds(10));

        // Assert
        response.IndexStatus.Should().Be(IndexStatus.PreviewExpired);
        response.UsedPreviewHandoff.Should().BeFalse();
        _mocker.GetMock<IPodcastUpdater>().Verify(
            x => x.Update(It.IsAny<Podcast>(), It.IsAny<bool>(), It.IsAny<IndexingContext>()),
            Times.Never);
        _logger.Entries.Should().Contain(entry =>
            entry.Level == LogLevel.Warning &&
            entry.Message.StartsWith(Indexer.PreviewHandoffExpiredMessagePrefix));
    }

    [Fact(DisplayName =
        "A backlog confirm that requires a preview returns PreviewExpired, emits IndexerPreviewHandoffExpired at Warning, and never calls Update when reading the kept hand-off fails, because an unreadable preview must not fall back to the slow full walk.")]
    public async Task confirm_requiring_preview_when_the_handoff_cannot_be_read_returns_preview_expired_without_walking()
    {
        // Arrange
        await _handoffs.Save(_podcast.Id, [_previewed], 1, 0, _time.GetUtcNow().UtcDateTime);
        _handoffs.GetError = new InvalidOperationException(_fixture.Create<string>());
        var sut = _mocker.CreateInstance<Indexer>();

        // Act
        var response = await sut.Index(_podcast.Id, ConfirmPreviewContext).WaitAsync(TimeSpan.FromSeconds(10));

        // Assert
        response.IndexStatus.Should().Be(IndexStatus.PreviewExpired);
        response.UsedPreviewHandoff.Should().BeFalse();
        response.UpdatedEpisodes.Should().BeNull();
        _mocker.GetMock<IPodcastUpdater>().Verify(
            x => x.Update(It.IsAny<Podcast>(), It.IsAny<bool>(), It.IsAny<IndexingContext>()),
            Times.Never);
        _logger.Entries.Should().Contain(entry =>
            entry.Level == LogLevel.Warning &&
            entry.Message.StartsWith(Indexer.PreviewHandoffExpiredMessagePrefix));
    }

    [Fact(DisplayName =
        "A backlog confirm that requires a preview still indexes the kept episodes and discards the hand-off when run within the 10-minute window.")]
    public async Task confirm_requiring_preview_within_window_uses_the_handoff()
    {
        // Arrange
        await _handoffs.Save(_podcast.Id, [_previewed], 1, 0, _time.GetUtcNow().UtcDateTime);
        _time.Advance(TimeSpan.FromSeconds(IndexPreviewHandoff.LifetimeSeconds - 1));
        var sut = _mocker.CreateInstance<Indexer>();

        // Act
        var response = await sut.Index(_podcast.Id, ConfirmPreviewContext).WaitAsync(TimeSpan.FromSeconds(10));

        // Assert
        response.IndexStatus.Should().Be(IndexStatus.Performed);
        response.UsedPreviewHandoff.Should().BeTrue();
        _updateContext!.PreviewedEpisodes.Should().NotBeNull();
        _updateContext.PreviewedEpisodes!.Select(x => x.Id).Should().Equal(_previewed.Id);
        _handoffs.Contains(_podcast.Id).Should().BeFalse();
    }

    [Fact(DisplayName =
        "A backlog confirm cut by the on-demand budget keeps the hand-off, and the retry within the window indexes the same previewed episodes with the preview, answers Performed and then discards it, because the scoped enrichment must stay retry-safe (#1661).")]
    public async Task retry_after_a_budget_cut_converges_on_the_retained_handoff()
    {
        // Arrange
        await _handoffs.Save(_podcast.Id, [_previewed], 1, 0, _time.GetUtcNow().UtcDateTime);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _update = async () =>
        {
            var token = PodcastRunScope.Current.CancellationToken;
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return Result();
        };
        var sut = _mocker.CreateInstance<Indexer>();
        var cutRun = sut.Index(_podcast.Id, ConfirmPreviewContext);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        _time.Advance(_budget.OnDemandBudget);
        var cut = await cutRun.WaitAsync(TimeSpan.FromSeconds(10));
        _update = () => Task.FromResult(Result());

        // Act
        var retry = await sut.Index(_podcast.Id, ConfirmPreviewContext).WaitAsync(TimeSpan.FromSeconds(10));

        // Assert
        cut.IndexStatus.Should().Be(IndexStatus.TimedOut);
        retry.IndexStatus.Should().Be(IndexStatus.Performed);
        retry.UsedPreviewHandoff.Should().BeTrue();
        _updateContext!.PreviewedEpisodes!.Select(x => x.Id).Should().Equal(_previewed.Id);
        _handoffs.Contains(_podcast.Id).Should().BeFalse();
    }

    [Fact(DisplayName =
        "A backlog confirm that requires a preview and finds none still returns PreviewExpired without saving any episode, because the scoped enrichment must not change the 409 previewExpired contract (#1661).")]
    public async Task preview_expired_confirm_saves_no_episodes()
    {
        // Arrange
        var episodes = new InMemoryEpisodeRepository();
        _mocker.Use<IEpisodeRepository>(episodes);
        var sut = _mocker.CreateInstance<Indexer>();

        // Act
        var response = await sut.Index(_podcast.Id, ConfirmPreviewContext).WaitAsync(TimeSpan.FromSeconds(10));

        // Assert
        response.IndexStatus.Should().Be(IndexStatus.PreviewExpired);
        episodes.SavedEpisodes.Should().BeEmpty();
        _mocker.GetMock<IPodcastUpdater>().Verify(
            x => x.Update(It.IsAny<Podcast>(), It.IsAny<bool>(), It.IsAny<IndexingContext>()),
            Times.Never);
    }

    private IndexPodcastResult Result() =>
        new(
            _podcast,
            new EpisodeMergeResult([], [_previewed], [], []),
            new FilterResult([]),
            new EnrichmentResults([]),
            SpotifyBypassed: false,
            YouTubeBypassed: false);
}
