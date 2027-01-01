using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using RedditPodcastPoster.Episodes.TestSupport;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.Tests.Support;
using RedditPodcastPoster.PodcastServices.Updaters;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Models;

namespace RedditPodcastPoster.PodcastServices.Tests.BusinessRules.Indexing;

/// <summary>
/// #1656 / #1655: the backlog preview already walked the catalogue and found the episodes an index would add (plus
/// cross-platform merge candidates). The preview hands that set over cleanly, and the confirm's full <c>Update</c>
/// enriches, filters and saves only what the hand-off touched without discovering or re-enriching the stored backlog.
/// </summary>
public class PodcastUpdaterPreviewHandoffRules
{
    private static readonly DateTime ReleasedSince = DomainTestFixture.UtcDateDaysAgo(400);
    private static readonly DateTime EpisodeRelease = DomainTestFixture.UtcDateDaysAgo(30);
    private static readonly TimeSpan MinimumDuration = PodcastUpdaterTestHarness.DefaultPostingCriteria.MinimumDuration;

    private readonly DomainTestFixture _fixture = new();
    private readonly RecordingLogger<PodcastUpdater> _logger = new();
    private readonly PodcastUpdaterTestHarness _harness;
    private readonly Podcast _podcast;

    public PodcastUpdaterPreviewHandoffRules()
    {
        _harness = new PodcastUpdaterTestHarness(logger: _logger);
        _podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        _harness.PodcastRepository.Seed(_podcast);
    }

    [Fact(DisplayName =
        "A preview hands over every episode it found, including one the elimination terms remove, and that one is not yet flagged Removed, because the confirm's own pass applies the terms and must save it as removed exactly as a full index would.")]
    public async Task preview_hands_over_every_found_episode_unflagged_by_the_elimination_filter()
    {
        // Arrange
        var eliminated = CreateDiscoveredEpisode();
        var kept = CreateDiscoveredEpisode();
        _harness.EpisodeProvider
            .Setup(x => x.GetEpisodes(_podcast, It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync([eliminated, kept]);
        _harness.PodcastFilter
            .Setup(x => x.Filter(
                It.IsAny<PodcastBase>(),
                It.IsAny<IEnumerable<Episode>>(),
                It.IsAny<List<string>>()))
            .Returns(() =>
            {
                // The real filter marks what it eliminates as removed, in place.
                eliminated.Removed = true;
                return new FilterResult([new FilteredEpisode(eliminated, [_fixture.Create<string>()])]);
            });

        // Act
        var result = await _harness.Updater.Preview(
            _podcast,
            PodcastUpdaterTestHarness.DefaultIndexingContext(ReleasedSince));

        // Assert
        result.NewEpisodeCount.Should().Be(1);
        result.Episodes.Should().NotBeNull();
        result.Episodes!.Select(x => x.Id).Should().BeEquivalentTo([eliminated.Id, kept.Id]);
        result.Episodes!.Should().OnlyContain(x => !x.Removed);
    }

    [Fact(DisplayName =
        "A confirm indexing a previewed episode that matches an elimination term saves it flagged Removed, because the preview handed it off unflagged so the confirm's filter still marks and persists it.")]
    public async Task confirm_saves_an_eliminated_previewed_episode_as_removed()
    {
        // Arrange
        var eliminated = CreateDiscoveredEpisode();
        var kept = CreateDiscoveredEpisode();
        var eliminatedSpotifyId = EpisodeServicePresence.SpotifyEpisodeId(eliminated)!;
        var keptSpotifyId = EpisodeServicePresence.SpotifyEpisodeId(kept)!;
        var term = _fixture.Create<string>();
        _harness.EpisodeProvider
            .Setup(x => x.GetEpisodes(_podcast, It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync([eliminated, kept]);
        _harness.PodcastFilter
            .Setup(x => x.Filter(
                It.IsAny<PodcastBase>(),
                It.IsAny<IEnumerable<Episode>>(),
                It.IsAny<List<string>>()))
            .Returns((PodcastBase _, IEnumerable<Episode> eps, List<string> _) =>
            {
                var target = eps.FirstOrDefault(x =>
                    EpisodeServicePresence.SpotifyEpisodeId(x) == eliminatedSpotifyId);
                if (target is null)
                {
                    return new FilterResult([]);
                }

                target.Removed = true;
                return new FilterResult([new FilteredEpisode(target, [term])]);
            });

        var preview = await _harness.Updater.Preview(
            _podcast,
            PodcastUpdaterTestHarness.DefaultIndexingContext(ReleasedSince));
        var confirmContext = PodcastUpdaterTestHarness.DefaultIndexingContext(ReleasedSince) with
        {
            PreviewedEpisodes = preview.Episodes
        };

        // Act
        var result = await _harness.Updater.Update(_podcast, false, confirmContext);

        // Assert
        var persisted = await _harness.EpisodeRepository.GetByPodcastId(_podcast.Id).ToListAsync();
        result.FilterResult.FilteredEpisodes.Should().ContainSingle(x =>
            EpisodeServicePresence.SpotifyEpisodeId(x.Episode) == eliminatedSpotifyId);
        persisted.Should().ContainSingle(x =>
            EpisodeServicePresence.SpotifyEpisodeId(x) == eliminatedSpotifyId && x.Removed);
        persisted.Should().ContainSingle(x =>
            EpisodeServicePresence.SpotifyEpisodeId(x) == keptSpotifyId && !x.Removed);
    }

    [Fact(DisplayName =
        "A preview for an ignore-all podcast counts the episodes as ignored while handing them off unflagged, so disabling IgnoreAllEpisodes before confirm does not persist stale Ignored flags.")]
    public async Task preview_of_ignore_all_podcast_hands_off_unflagged_episodes()
    {
        // Arrange
        _podcast.IgnoreAllEpisodes = true;
        _podcast.BypassShortEpisodeChecking = true;
        var discovered = CreateDiscoveredEpisode();
        var spotifyId = EpisodeServicePresence.SpotifyEpisodeId(discovered)!;
        _harness.EpisodeProvider
            .Setup(x => x.GetEpisodes(_podcast, It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync([discovered]);

        // Act
        var preview = await _harness.Updater.Preview(
            _podcast,
            PodcastUpdaterTestHarness.DefaultIndexingContext(ReleasedSince));
        _podcast.IgnoreAllEpisodes = false;
        await _harness.Updater.Update(
            _podcast,
            false,
            PodcastUpdaterTestHarness.DefaultIndexingContext(ReleasedSince) with
            {
                PreviewedEpisodes = preview.Episodes
            });

        // Assert
        preview.NewEpisodeCount.Should().Be(1);
        preview.IgnoredEpisodeCount.Should().Be(1);
        preview.Episodes!.Single().Ignored.Should().BeFalse();
        _harness.EpisodeRepository.SavedEpisodes
            .Should().ContainSingle(x =>
                EpisodeServicePresence.SpotifyEpisodeId(x) == spotifyId && !x.Ignored);
    }

    [Fact(DisplayName =
        "A preview for an IndexRemoved podcast hands off episodes unflagged as Removed, so clearing IndexRemoved before confirm does not persist stale Removed flags or skip the elimination filter.")]
    public async Task preview_of_index_removed_podcast_hands_off_unflagged_episodes()
    {
        // Arrange
        _podcast.Removed = true;
        _podcast.IndexRemoved = true;
        var discovered = CreateDiscoveredEpisode();
        var spotifyId = EpisodeServicePresence.SpotifyEpisodeId(discovered)!;
        _harness.EpisodeProvider
            .Setup(x => x.GetEpisodes(_podcast, It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync([discovered]);

        // Act
        var preview = await _harness.Updater.Preview(
            _podcast,
            PodcastUpdaterTestHarness.DefaultIndexingContext(ReleasedSince));
        _podcast.Removed = false;
        _podcast.IndexRemoved = false;
        await _harness.Updater.Update(
            _podcast,
            false,
            PodcastUpdaterTestHarness.DefaultIndexingContext(ReleasedSince) with
            {
                PreviewedEpisodes = preview.Episodes
            });

        // Assert
        preview.NewEpisodeCount.Should().Be(1);
        preview.Episodes!.Single().Removed.Should().BeFalse();
        _harness.EpisodeRepository.SavedEpisodes
            .Should().ContainSingle(x =>
                EpisodeServicePresence.SpotifyEpisodeId(x) == spotifyId && !x.Removed);
    }

    [Fact(DisplayName =
        "A preview hands off cross-platform merge candidates alongside new additions, so confirm merges a newly discovered platform onto an existing stored episode without repeating the walk.")]
    public async Task preview_hands_off_cross_platform_merge_candidates_and_confirm_merges_them()
    {
        // Arrange
        var stored = _fixture.CreateStoredEpisodeWithSpotifyOnly(
            _podcast,
            release: EpisodeRelease,
            length: MinimumDuration + _fixture.CreateDuration());
        _harness.EpisodeRepository.Seed(stored);
        var youTubeCandidate = _fixture.CreateYouTubeCatalogueEpisodeSameDayAs(
            stored,
            _fixture.CreateNonMidnightTimeOfDay(),
            b => b.WithTitle(stored.Title).WithDuration(stored.Length));
        var expectedYouTubeId = EpisodeServicePresence.YouTubeEpisodeId(youTubeCandidate)!;
        _harness.EpisodeProvider
            .Setup(x => x.GetEpisodes(_podcast, It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync([youTubeCandidate]);

        // Act
        var preview = await _harness.Updater.Preview(
            _podcast,
            PodcastUpdaterTestHarness.DefaultIndexingContext(ReleasedSince));
        var result = await _harness.Updater.Update(
            _podcast,
            false,
            PodcastUpdaterTestHarness.DefaultIndexingContext(ReleasedSince) with
            {
                PreviewedEpisodes = preview.Episodes
            });

        // Assert
        preview.NewEpisodeCount.Should().Be(0);
        preview.Episodes.Should().ContainSingle(x =>
            EpisodeServicePresence.YouTubeEpisodeId(x) == expectedYouTubeId);
        result.MergeResult.AddedEpisodes.Should().BeEmpty();
        result.MergeResult.MergedEpisodes.Should().ContainSingle(x => x.Existing.Id == stored.Id);
        EpisodeServicePresence.YouTubeEpisodeId(_harness.EpisodeRepository.GetStored(stored.Id))
            .Should().Be(expectedYouTubeId);
        _harness.EpisodeRepository.SavedEpisodes.Should().ContainSingle(x => x.Id == stored.Id);
        _harness.EpisodeProvider.Verify(
            x => x.GetEpisodes(It.IsAny<PodcastBase>(), It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "A full update given the episodes a preview found saves exactly those episodes, emits IndexerPreviewHandoffUsed at Warning, and never discovers, because the confirm must not repeat the catalogue walk and its marker must reach App Insights.")]
    public async Task update_with_previewed_episodes_saves_them_without_discovering_and_logs_warning()
    {
        // Arrange
        var first = CreateDiscoveredEpisode();
        var second = CreateDiscoveredEpisode();
        var context = PodcastUpdaterTestHarness.DefaultIndexingContext(ReleasedSince) with
        {
            PreviewedEpisodes = [first, second]
        };

        // Act
        var result = await _harness.Updater.Update(_podcast, false, context);

        // Assert
        result.MergeResult.AddedEpisodes.Select(x => x.Id).Should().BeEquivalentTo([first.Id, second.Id]);
        _harness.EpisodeRepository.SavedEpisodes.Select(x => x.Id).Should().BeEquivalentTo([first.Id, second.Id]);
        _harness.EpisodeProvider.Verify(
            x => x.GetEpisodes(It.IsAny<PodcastBase>(), It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()),
            Times.Never);
        PodcastUpdater.PreviewHandoffUsedMessagePrefix.Should().Be("IndexerPreviewHandoffUsed");
        _logger.Entries.Should().Contain(entry =>
            entry.Level == LogLevel.Warning &&
            entry.Message.StartsWith(PodcastUpdater.PreviewHandoffUsedMessagePrefix));
    }

    [Fact(DisplayName =
        "A preview-backed confirm enriches and filters only the episodes touched by the hand-off, leaving unrelated stored episodes in the backlog window untouched while preserving collision context and lookup misses.")]
    public async Task update_with_previewed_episodes_does_not_enrich_or_filter_unrelated_stored_episodes()
    {
        // Arrange
        var unrelatedStored = _fixture.CreateStoredEpisodeWithSpotifyOnly(
            _podcast,
            release: DomainTestFixture.UtcDateDaysAgo(200),
            length: MinimumDuration + _fixture.CreateDuration());
        _harness.EpisodeRepository.Seed(unrelatedStored);
        await _harness.MissesStore.UpsertAsync(new EpisodeLookupMisses
        {
            Id = _podcast.Id,
            Misses =
            [
                new EpisodeLookupMiss
                {
                    EpisodeId = unrelatedStored.Id,
                    Platform = Service.Apple,
                    LastFullAttemptUtc = DomainTestFixture.UtcDaysAgo(5)
                }
            ]
        });

        var fresh = CreateDiscoveredEpisode();
        IEnumerable<Episode>? enrichmentContextSeen = null;
        IList<Episode>? enrichedTargetsSeen = null;
        IEnumerable<Episode>? filteredTargetsSeen = null;
        _harness.EpisodeEnricher
            .Setup(x => x.EnrichEpisodes(
                _podcast,
                It.IsAny<IEnumerable<Episode>>(),
                It.IsAny<IList<Episode>>(),
                It.IsAny<IndexingContext>()))
            .Callback<PodcastBase, IEnumerable<Episode>, IList<Episode>, IndexingContext>((_, contextEps, targetEps, _) =>
            {
                enrichmentContextSeen = contextEps.ToList();
                enrichedTargetsSeen = targetEps.ToList();
            })
            .ReturnsAsync(new EnrichmentResults([]));
        _harness.PodcastFilter
            .Setup(x => x.Filter(
                _podcast,
                It.IsAny<IEnumerable<Episode>>(),
                It.IsAny<List<string>>()))
            .Callback<PodcastBase, IEnumerable<Episode>, List<string>>((_, targetEps, _) =>
            {
                filteredTargetsSeen = targetEps.ToList();
            })
            .Returns(new FilterResult([]));

        var context = PodcastUpdaterTestHarness.DefaultIndexingContext(ReleasedSince) with
        {
            PreviewedEpisodes = [fresh]
        };

        // Act
        await _harness.Updater.Update(_podcast, false, context);

        // Assert
        enrichedTargetsSeen!.Select(x => x.Id).Should().Equal(fresh.Id);
        filteredTargetsSeen!.Select(x => x.Id).Should().Equal(fresh.Id);
        enrichmentContextSeen!.Select(x => x.Id).Should().Contain(unrelatedStored.Id);
        _harness.EpisodeRepository.SavedEpisodes.Select(x => x.Id).Should().Equal(fresh.Id);
        var missesDoc = await _harness.MissesStore.GetAsync(_podcast.Id);
        missesDoc.Should().NotBeNull();
        missesDoc!.Misses.Should().ContainSingle(m => m.EpisodeId == unrelatedStored.Id);
    }

    [Fact(DisplayName =
        "A full update given previewed episodes merges one the catalogue stored since the preview instead of adding a duplicate, because the hourly indexer may have saved it between the count and the confirm.")]
    public async Task update_with_previewed_episodes_merges_one_stored_since_the_preview()
    {
        // Arrange
        var stored = _fixture.CreateStoredEpisodeWithSpotifyOnly(_podcast, release: EpisodeRelease);
        _harness.EpisodeRepository.Seed(stored);
        var previewedAlreadyStored = _fixture.CreateSpotifyCatalogueEpisode(b => b
            .WithSpotifyId(EpisodeServicePresence.SpotifyEpisodeId(stored)!)
            .WithSpotifyUrl(EpisodeServicePresence.TryGetUrl(stored, ServiceKeys.Spotify)!)
            .WithRelease(EpisodeRelease)
            .WithDuration(stored.Length)
            .WithTitle(stored.Title));
        var fresh = CreateDiscoveredEpisode();
        var context = PodcastUpdaterTestHarness.DefaultIndexingContext(ReleasedSince) with
        {
            PreviewedEpisodes = [previewedAlreadyStored, fresh]
        };

        // Act
        var result = await _harness.Updater.Update(_podcast, false, context);

        // Assert
        result.MergeResult.AddedEpisodes.Select(x => x.Id).Should().Equal(fresh.Id);
        _harness.EpisodeRepository.SavedEpisodes
            .Where(x => EpisodeServicePresence.SpotifyEpisodeId(x) == EpisodeServicePresence.SpotifyEpisodeId(stored))
            .Select(x => x.Id)
            .Should().OnlyContain(id => id == stored.Id);
    }

    [Fact(DisplayName =
        "A full update given previewed episodes still drops one whose service URL a film, TV episode or news report now owns, because ownership can change between the count and the confirm.")]
    public async Task update_with_previewed_episodes_still_drops_catalogue_owned_urls()
    {
        // Arrange
        var owned = CreateDiscoveredEpisode();
        var free = CreateDiscoveredEpisode();
        _harness.UrlMembershipLookup
            .Setup(x => x.FindCatalogueServiceUrlOwner(
                EpisodeServicePresence.TryGetUrl(owned, ServiceKeys.Spotify)!,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CatalogueServiceUrlOwner(SubmitClassification.Film, ParentName: null));
        var context = PodcastUpdaterTestHarness.DefaultIndexingContext(ReleasedSince) with
        {
            PreviewedEpisodes = [owned, free]
        };

        // Act
        var result = await _harness.Updater.Update(_podcast, false, context);

        // Assert
        result.MergeResult.AddedEpisodes.Select(x => x.Id).Should().Equal(free.Id);
        _harness.EpisodeRepository.SavedEpisodes.Select(x => x.Id).Should().NotContain(owned.Id);
    }

    [Fact(DisplayName =
        "A full update with no previewed episodes discovers as it always did, because only a confirm that holds a live preview may skip the walk.")]
    public async Task update_without_previewed_episodes_discovers()
    {
        // Arrange
        var discovered = CreateDiscoveredEpisode();
        _harness.EpisodeProvider
            .Setup(x => x.GetEpisodes(_podcast, It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync([discovered]);
        var context = PodcastUpdaterTestHarness.DefaultIndexingContext(ReleasedSince);

        // Act
        var result = await _harness.Updater.Update(_podcast, false, context);

        // Assert
        result.MergeResult.AddedEpisodes.Select(x => x.Id).Should().Equal(discovered.Id);
        _harness.EpisodeProvider.Verify(
            x => x.GetEpisodes(_podcast, It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()),
            Times.Once);
    }

    private Episode CreateDiscoveredEpisode() =>
        _fixture.CreateSpotifyCatalogueEpisode(b => b
            .WithRelease(EpisodeRelease)
            .WithDuration(MinimumDuration + _fixture.CreateDuration()));
}
