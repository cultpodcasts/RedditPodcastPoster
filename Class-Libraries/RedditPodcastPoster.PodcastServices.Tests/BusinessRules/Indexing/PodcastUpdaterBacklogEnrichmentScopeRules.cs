using FluentAssertions;
using Moq;
using RedditPodcastPoster.Episodes.TestSupport;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.Tests.Support;
using RedditPodcastPoster.PodcastServices.Updaters;

namespace RedditPodcastPoster.PodcastServices.Tests.BusinessRules.Indexing;

/// <summary>
/// #1661: the backlog confirm's <c>ReleasedSince</c> is the Unix epoch, so every stored episode of the back catalogue is
/// "in window". The synchronous on-demand budget (150 s, Cloudflare ~100 s) cannot afford re-enriching all of them, so
/// the confirm enriches and filters only the episodes the pass added or merged. The hourly indexer, hub Index and Index
/// CLI keep their normal enrichment set.
/// </summary>
public class PodcastUpdaterBacklogEnrichmentScopeRules
{
    private const int LargeHandoffCount = 250;
    private const int LargeStoredCount = 250;

    private static readonly DateTime ReleasedSince = DomainTestFixture.UtcDateDaysAgo(400);
    private static readonly DateTime EpisodeRelease = DomainTestFixture.UtcDateDaysAgo(30);
    private static readonly TimeSpan MinimumDuration = PodcastUpdaterTestHarness.DefaultPostingCriteria.MinimumDuration;

    private readonly DomainTestFixture _fixture = new();
    private readonly PodcastUpdaterTestHarness _harness = new();
    private readonly Podcast _podcast;

    private List<Episode>? _enrichedTargets;
    private List<Episode>? _enrichmentContext;
    private int _enrichCalls;
    private List<Episode>? _filteredTargets;

    public PodcastUpdaterBacklogEnrichmentScopeRules()
    {
        _podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        _harness.PodcastRepository.Seed(_podcast);
        _harness.EpisodeEnricher
            .Setup(x => x.EnrichEpisodes(
                It.IsAny<PodcastBase>(),
                It.IsAny<IEnumerable<Episode>>(),
                It.IsAny<IList<Episode>>(),
                It.IsAny<IndexingContext>()))
            .Callback<PodcastBase, IEnumerable<Episode>, IList<Episode>, IndexingContext>((_, context, targets, _) =>
            {
                _enrichCalls++;
                _enrichmentContext = context.ToList();
                _enrichedTargets = targets.ToList();
            })
            .ReturnsAsync(new EnrichmentResults([]));
        _harness.PodcastFilter
            .Setup(x => x.Filter(
                It.IsAny<PodcastBase>(),
                It.IsAny<IEnumerable<Episode>>(),
                It.IsAny<List<string>>()))
            .Callback<PodcastBase, IEnumerable<Episode>, List<string>>((_, targets, _) =>
                _filteredTargets = targets.ToList())
            .Returns(new FilterResult([]));
    }

    private IndexingContext BacklogContext =>
        PodcastUpdaterTestHarness.DefaultIndexingContext(ReleasedSince) with { UseBacklogPreviewHandoff = true };

    [Fact(DisplayName =
        "A direct backlog confirm that walks the catalogue enriches and filters only the episodes it added or merged, not the unrelated stored back catalogue, because the whole stored catalogue is in the epoch-floored window and re-enriching it can outlive the synchronous budget.")]
    public async Task direct_backlog_confirm_enriches_only_added_and_merged_episodes()
    {
        // Arrange
        var unrelatedStored = CreateStoredEpisode(DomainTestFixture.UtcDateDaysAgo(200));
        var mergeableStored = CreateStoredEpisode(EpisodeRelease);
        _harness.EpisodeRepository.Seed(unrelatedStored, mergeableStored);
        var youTubeCandidate = _fixture.CreateYouTubeCatalogueEpisodeSameDayAs(
            mergeableStored,
            _fixture.CreateNonMidnightTimeOfDay(),
            b => b.WithTitle(mergeableStored.Title).WithDuration(mergeableStored.Length));
        var fresh = CreateDiscoveredEpisode();
        _harness.EpisodeProvider
            .Setup(x => x.GetEpisodes(_podcast, It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync([youTubeCandidate, fresh]);

        // Act
        var result = await _harness.Updater.Update(_podcast, false, BacklogContext);

        // Assert
        result.MergeResult.AddedEpisodes.Select(x => x.Id).Should().Equal(fresh.Id);
        result.MergeResult.MergedEpisodes.Select(x => x.Existing.Id).Should().Equal(mergeableStored.Id);
        _enrichCalls.Should().Be(1);
        _enrichedTargets!.Select(x => x.Id).Should().BeEquivalentTo([fresh.Id, mergeableStored.Id]);
        _enrichedTargets!.Select(x => x.Id).Should().NotContain(unrelatedStored.Id);
        _enrichmentContext!.Select(x => x.Id).Should().Contain(unrelatedStored.Id);
        _filteredTargets!.Select(x => x.Id).Should().BeEquivalentTo([fresh.Id, mergeableStored.Id]);
        _harness.EpisodeRepository.SavedEpisodes.Select(x => x.Id)
            .Should().BeEquivalentTo([fresh.Id, mergeableStored.Id]);
    }

    [Fact(DisplayName =
        "A preview-backed backlog confirm with hundreds of new episodes over a large stored catalogue hands the enricher only the new episodes and keeps the stored catalogue as context, because the enrichment population must not grow with the back catalogue.")]
    public async Task large_previewed_handoff_enriches_only_the_handed_off_episodes()
    {
        // Arrange
        var stored = SeedLargeStoredCatalogue();
        var handoff = Enumerable.Range(0, LargeHandoffCount).Select(_ => CreateDiscoveredEpisode()).ToList();
        var context = BacklogContext with { PreviewedEpisodes = handoff };

        // Act
        var result = await _harness.Updater.Update(_podcast, false, context);

        // Assert
        result.MergeResult.AddedEpisodes.Should().HaveCount(LargeHandoffCount);
        _enrichCalls.Should().Be(1);
        _enrichedTargets!.Select(x => x.Id).Should().BeEquivalentTo(handoff.Select(x => x.Id));
        _enrichedTargets.Should().HaveCount(LargeHandoffCount);
        _enrichmentContext!.Select(x => x.Id).Should().Contain(stored.Select(x => x.Id));
        _harness.EpisodeRepository.SavedEpisodes.Should().HaveCount(LargeHandoffCount);
    }

    [Fact(DisplayName =
        "A direct backlog confirm that discovers hundreds of new episodes over a large stored catalogue hands the enricher only the new episodes, because the scope is the added and merged set whichever way the confirm found them.")]
    public async Task large_direct_backlog_walk_enriches_only_the_added_episodes()
    {
        // Arrange
        var stored = SeedLargeStoredCatalogue();
        var discovered = Enumerable.Range(0, LargeHandoffCount).Select(_ => CreateDiscoveredEpisode()).ToList();
        _harness.EpisodeProvider
            .Setup(x => x.GetEpisodes(_podcast, It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync(discovered);

        // Act
        var result = await _harness.Updater.Update(_podcast, false, BacklogContext);

        // Assert
        result.MergeResult.AddedEpisodes.Should().HaveCount(LargeHandoffCount);
        _enrichCalls.Should().Be(1);
        _enrichedTargets!.Should().HaveCount(LargeHandoffCount);
        _enrichedTargets.Select(x => x.Id).Should().BeEquivalentTo(discovered.Select(x => x.Id));
        _enrichmentContext!.Select(x => x.Id).Should().Contain(stored.Select(x => x.Id));
    }

    [Fact(DisplayName =
        "A backlog confirm whose enrichment is cut by the on-demand budget saves nothing, and a retry with the same previewed episodes saves each exactly once, because the cut must be retry-safe and converge without duplicating episodes.")]
    public async Task budget_cut_backlog_confirm_saves_nothing_and_the_retry_converges_without_duplicates()
    {
        // Arrange
        var handoff = Enumerable.Range(0, 3).Select(_ => CreateDiscoveredEpisode()).ToList();
        var context = BacklogContext with { PreviewedEpisodes = handoff };
        _harness.EpisodeEnricher
            .SetupSequence(x => x.EnrichEpisodes(
                It.IsAny<PodcastBase>(),
                It.IsAny<IEnumerable<Episode>>(),
                It.IsAny<IList<Episode>>(),
                It.IsAny<IndexingContext>()))
            .ThrowsAsync(new OperationCanceledException())
            .ReturnsAsync(new EnrichmentResults([]));

        // Act
        var firstAttempt = async () => await _harness.Updater.Update(_podcast, false, context);
        await firstAttempt.Should().ThrowAsync<OperationCanceledException>();
        var savedAfterCut = _harness.EpisodeRepository.SavedEpisodes.Count;
        var retry = await _harness.Updater.Update(_podcast, false, context);

        // Assert
        savedAfterCut.Should().Be(0);
        retry.MergeResult.AddedEpisodes.Select(x => x.Id).Should().BeEquivalentTo(handoff.Select(x => x.Id));
        _harness.EpisodeRepository.SavedEpisodes.Select(x => x.Id)
            .Should().BeEquivalentTo(handoff.Select(x => x.Id));
        (await _harness.EpisodeRepository.Count(_podcast.Id)).Should().Be(handoff.Count);
    }

    [Fact(DisplayName =
        "A non-backlog index pass such as the hourly indexer still enriches and filters every in-window stored episode alongside the new ones, because only the backlog confirm narrows its enrichment set.")]
    public async Task non_backlog_index_still_enriches_the_full_in_window_set()
    {
        // Arrange
        var unrelatedStored = CreateStoredEpisode(DomainTestFixture.UtcDateDaysAgo(200));
        _harness.EpisodeRepository.Seed(unrelatedStored);
        var fresh = CreateDiscoveredEpisode();
        _harness.EpisodeProvider
            .Setup(x => x.GetEpisodes(_podcast, It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync([fresh]);
        var hourlyContext = PodcastUpdaterTestHarness.DefaultIndexingContext(ReleasedSince);

        // Act
        await _harness.Updater.Update(_podcast, false, hourlyContext);

        // Assert
        hourlyContext.ScopesEnrichmentToAddedAndMerged.Should().BeFalse();
        _enrichedTargets!.Select(x => x.Id).Should().BeEquivalentTo([fresh.Id, unrelatedStored.Id]);
        _filteredTargets!.Select(x => x.Id).Should().BeEquivalentTo([fresh.Id, unrelatedStored.Id]);
    }

    private List<Episode> SeedLargeStoredCatalogue()
    {
        var stored = Enumerable.Range(0, LargeStoredCount)
            .Select(i => CreateStoredEpisode(DomainTestFixture.UtcDateDaysAgo(60 + i)))
            .ToList();
        _harness.EpisodeRepository.Seed(stored.ToArray());
        return stored;
    }

    private Episode CreateStoredEpisode(DateTime release) =>
        _fixture.CreateStoredEpisodeWithSpotifyOnly(
            _podcast,
            release: release,
            length: MinimumDuration + _fixture.CreateDuration());

    private Episode CreateDiscoveredEpisode() =>
        _fixture.CreateSpotifyCatalogueEpisode(b => b
            .WithRelease(EpisodeRelease)
            .WithDuration(MinimumDuration + _fixture.CreateDuration()));
}
