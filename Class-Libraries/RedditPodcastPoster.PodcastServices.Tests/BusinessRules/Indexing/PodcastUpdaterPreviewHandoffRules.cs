using FluentAssertions;
using Moq;
using RedditPodcastPoster.Episodes.TestSupport;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;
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
/// #1656 / #1655: the backlog preview already walked the catalogue and found the episodes an index would add. The
/// preview hands that set over, and the confirm's full <c>Update</c> saves exactly it without discovering again. These
/// rules pin what is handed over and that the confirm still merges against what is stored now.
/// </summary>
public class PodcastUpdaterPreviewHandoffRules
{
    private static readonly DateTime ReleasedSince = DomainTestFixture.UtcDateDaysAgo(400);
    private static readonly DateTime EpisodeRelease = DomainTestFixture.UtcDateDaysAgo(30);
    private static readonly TimeSpan MinimumDuration = PodcastUpdaterTestHarness.DefaultPostingCriteria.MinimumDuration;

    private readonly DomainTestFixture _fixture = new();
    private readonly PodcastUpdaterTestHarness _harness = new();
    private readonly Podcast _podcast;

    public PodcastUpdaterPreviewHandoffRules()
    {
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
                It.IsAny<Podcast>(),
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
        "A full update given the episodes a preview found saves exactly those episodes and never discovers, because the confirm must not repeat the catalogue walk that is slower than the on-demand budget.")]
    public async Task update_with_previewed_episodes_saves_them_without_discovering()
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
            x => x.GetEpisodes(It.IsAny<Podcast>(), It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()),
            Times.Never);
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
