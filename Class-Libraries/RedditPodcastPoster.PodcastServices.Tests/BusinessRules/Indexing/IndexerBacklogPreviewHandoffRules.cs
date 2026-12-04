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
            .Setup(x => x.CreateAsync(It.IsAny<Podcast>(), It.IsAny<Episode?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SubjectEnrichmentOptions(null, null, null, string.Empty));
    }

    private IndexingContext BacklogContext => new(ReleasedSince) { UseBacklogPreviewHandoff = true };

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
        "A backlog confirm run after the preview's hand-off expired discovers for itself and leaves nothing behind, because an old snapshot must not be mistaken for the catalogue's current state.")]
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

    private IndexPodcastResult Result() =>
        new(
            _podcast,
            new EpisodeMergeResult([], [_previewed], [], []),
            new FilterResult([]),
            new EnrichmentResults([]),
            SpotifyBypassed: false,
            YouTubeBypassed: false);
}
