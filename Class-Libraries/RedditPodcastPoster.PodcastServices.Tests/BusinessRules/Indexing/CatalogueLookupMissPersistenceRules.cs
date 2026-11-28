using System.Text.Json;
using FluentAssertions;
using Moq;
using RedditPodcastPoster.Persistence.Providers;
using RedditPodcastPoster.EpisodeLookup;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.Tests.Support;

namespace RedditPodcastPoster.PodcastServices.Tests.BusinessRules.Indexing;

/// <summary>
/// Index miss memory is stored on the <see cref="EpisodeLookupMisses"/> Cosmos document (not on the podcast):
/// out-of-scope entries are pruned, cap 50, and upsert/delete is a separate write from the podcast save (#1558).
/// </summary>
public class CatalogueLookupMissPersistenceRules
{
    private readonly DomainTestFixture _fixture = new();
    private static readonly JsonSerializerOptions CosmosJson =
        new JsonSerializerOptionsProvider().GetJsonSerializerOptions();
    private static readonly DateTime ReleasedSince = DomainTestFixture.UtcDateDaysAgo(14);
    private static readonly DateTime InWindowRelease = DomainTestFixture.UtcDateDaysAgo(3);

    [Fact(DisplayName =
        "Remembered misses for episodes that left the indexing window are removed when the miss document is saved.")]
    public async Task Out_of_scope_misses_are_pruned()
    {
        // Arrange
        var harness = new PodcastUpdaterTestHarness();
        var podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        var inScope = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast, release: InWindowRelease);
        var outOfScopeId = _fixture.CreateGuid();
        harness.MissesStore.Seed(new EpisodeLookupMisses
        {
            Id = podcast.Id,
            Misses =
            [
                new EpisodeLookupMiss
                {
                    EpisodeId = inScope.Id,
                    Platform = CataloguePlatforms.Spotify,
                    NewestCatalogueId = _fixture.CreateSpotifyId(),
                    ShowTotal = 10,
                    LastFullAttemptUtc = DomainTestFixture.UtcDaysAgo(0)
                },
                new EpisodeLookupMiss
                {
                    EpisodeId = outOfScopeId,
                    Platform = CataloguePlatforms.Spotify,
                    NewestCatalogueId = _fixture.CreateSpotifyId(),
                    ShowTotal = 10,
                    LastFullAttemptUtc = DomainTestFixture.UtcDaysAgo(1)
                }
            ]
        });
        harness.PodcastRepository.Seed(podcast);
        harness.EpisodeRepository.Seed(inScope);
        harness.EpisodeProvider
            .Setup(x => x.GetEpisodes(
                podcast,
                It.IsAny<IEnumerable<Episode>>(),
                It.IsAny<IndexingContext>()))
            .ReturnsAsync([]);

        // Act
        await harness.Updater.Update(
            podcast, enrichOnly: false, PodcastUpdaterTestHarness.DefaultIndexingContext(ReleasedSince));

        // Assert
        var upserted = harness.MissesStore.Upserted.Should().ContainSingle().Subject;
        upserted.Id.Should().Be(podcast.Id);
        upserted.Misses.Should().ContainSingle(m => m.EpisodeId == inScope.Id);
        upserted.Misses.Should().NotContain(m => m.EpisodeId == outOfScopeId);
    }

    [Fact(DisplayName =
        "Remembered misses are upserted on the EpisodeLookupMisses document, not written onto the podcast.")]
    public async Task Misses_use_separate_document_upsert()
    {
        // Arrange
        var harness = new PodcastUpdaterTestHarness();
        var podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        var episode = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast, release: InWindowRelease);
        harness.PodcastRepository.Seed(podcast);
        harness.EpisodeRepository.Seed(episode);
        harness.EpisodeProvider
            .Setup(x => x.GetEpisodes(
                podcast,
                It.IsAny<IEnumerable<Episode>>(),
                It.IsAny<IndexingContext>()))
            .ReturnsAsync([]);
        harness.LookupMisses.RecordMiss(
            podcast.Id,
            episode.Id,
            CataloguePlatforms.Spotify,
            _fixture.CreateSpotifyId(),
            12,
            DomainTestFixture.UtcDaysAgo(0));

        // Act
        await harness.Updater.Update(
            podcast, enrichOnly: false, PodcastUpdaterTestHarness.DefaultIndexingContext(ReleasedSince));

        // Assert
        var upserted = harness.MissesStore.Upserted.Should().ContainSingle().Subject;
        upserted.Id.Should().Be(podcast.Id);
        upserted.Misses.Should().ContainSingle(m =>
            m.EpisodeId == episode.Id && m.Platform == CataloguePlatforms.Spotify && m.ShowTotal == 12);
        var savedPodcast = harness.PodcastRepository.SavedPodcasts.Should().ContainSingle().Subject;
        savedPodcast.Id.Should().Be(podcast.Id);
        JsonSerializer.Serialize(savedPodcast, CosmosJson).Should().NotContain("lookupMisses",
            "the podcast save must not carry miss memory");
        typeof(Podcast).GetProperty("LookupMisses").Should().BeNull(
            "miss memory must not live on Podcast after the EpisodeLookupMisses container rework");
    }

    [Fact(DisplayName =
        "When remembered misses are unchanged, the miss document is not written and the podcast save has no lookupMisses.")]
    public async Task Unchanged_misses_do_not_write_the_miss_document()
    {
        // Arrange
        var harness = new PodcastUpdaterTestHarness();
        var podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        var episode = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast, release: InWindowRelease);
        harness.MissesStore.Seed(new EpisodeLookupMisses
        {
            Id = podcast.Id,
            Misses =
            [
                new EpisodeLookupMiss
                {
                    EpisodeId = episode.Id,
                    Platform = CataloguePlatforms.Spotify,
                    NewestCatalogueId = _fixture.CreateSpotifyId(),
                    ShowTotal = 8,
                    LastFullAttemptUtc = DomainTestFixture.UtcDaysAgo(0)
                }
            ]
        });
        harness.PodcastRepository.Seed(podcast);
        harness.EpisodeRepository.Seed(episode);
        harness.EpisodeProvider
            .Setup(x => x.GetEpisodes(
                podcast,
                It.IsAny<IEnumerable<Episode>>(),
                It.IsAny<IndexingContext>()))
            .ReturnsAsync([]);

        // Act
        await harness.Updater.Update(
            podcast, enrichOnly: false, PodcastUpdaterTestHarness.DefaultIndexingContext(ReleasedSince));

        // Assert
        harness.MissesStore.Upserted.Should().BeEmpty();
        harness.MissesStore.Deleted.Should().BeEmpty();
        var savedPodcast = harness.PodcastRepository.SavedPodcasts.Should().ContainSingle().Subject;
        JsonSerializer.Serialize(savedPodcast, CosmosJson).Should().NotContain("lookupMisses");
    }

    [Fact(DisplayName =
        "A miss document keeps at most 50 remembered misses, preferring the newest LastFullAttemptUtc.")]
    public async Task Caps_at_fifty_newest_by_last_full_attempt()
    {
        // Arrange
        var harness = new PodcastUpdaterTestHarness();
        var podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        const int seededMisses = 51;
        var oldestAttempt = DomainTestFixture.UtcDaysAgo(seededMisses);
        Guid? oldestEpisodeId = null;
        var misses = new List<EpisodeLookupMiss>(seededMisses);
        for (var i = 0; i < seededMisses; i++)
        {
            var episode = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast, release: InWindowRelease);
            harness.EpisodeRepository.Seed(episode);
            var attemptUtc = DomainTestFixture.UtcDaysAgo(seededMisses - i);
            if (i == 0)
            {
                oldestEpisodeId = episode.Id;
                oldestAttempt.Should().Be(attemptUtc);
            }

            misses.Add(new EpisodeLookupMiss
            {
                EpisodeId = episode.Id,
                Platform = CataloguePlatforms.Spotify,
                NewestCatalogueId = _fixture.CreateSpotifyId(),
                ShowTotal = 10,
                LastFullAttemptUtc = attemptUtc
            });
        }

        harness.MissesStore.Seed(new EpisodeLookupMisses { Id = podcast.Id, Misses = misses });
        harness.PodcastRepository.Seed(podcast);
        harness.EpisodeProvider
            .Setup(x => x.GetEpisodes(
                podcast,
                It.IsAny<IEnumerable<Episode>>(),
                It.IsAny<IndexingContext>()))
            .ReturnsAsync([]);

        // Act
        await harness.Updater.Update(
            podcast, enrichOnly: false, PodcastUpdaterTestHarness.DefaultIndexingContext(ReleasedSince));

        // Assert
        var upserted = harness.MissesStore.Upserted.Should().ContainSingle().Subject;
        upserted.Misses.Should().HaveCount(50);
        upserted.Misses.Should().NotContain(m => m.EpisodeId == oldestEpisodeId);
        upserted.Misses.Should().NotContain(m => m.LastFullAttemptUtc == oldestAttempt);
    }

    [Fact(DisplayName =
        "When every remembered miss is cleared or pruned, the EpisodeLookupMisses document is deleted.")]
    public async Task Empty_miss_document_is_deleted()
    {
        // Arrange
        var harness = new PodcastUpdaterTestHarness();
        var podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        var episode = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast, release: InWindowRelease);
        harness.MissesStore.Seed(new EpisodeLookupMisses
        {
            Id = podcast.Id,
            Misses =
            [
                new EpisodeLookupMiss
                {
                    EpisodeId = episode.Id,
                    Platform = CataloguePlatforms.Spotify,
                    NewestCatalogueId = _fixture.CreateSpotifyId(),
                    ShowTotal = 3,
                    LastFullAttemptUtc = DomainTestFixture.UtcDaysAgo(0)
                }
            ]
        });
        harness.PodcastRepository.Seed(podcast);
        harness.EpisodeRepository.Seed(episode);
        harness.EpisodeProvider
            .Setup(x => x.GetEpisodes(
                podcast,
                It.IsAny<IEnumerable<Episode>>(),
                It.IsAny<IndexingContext>()))
            .ReturnsAsync([]);
        harness.LookupMisses.Clear(podcast.Id, episode.Id, CataloguePlatforms.Spotify);

        // Act
        await harness.Updater.Update(
            podcast, enrichOnly: false, PodcastUpdaterTestHarness.DefaultIndexingContext(ReleasedSince));

        // Assert
        harness.MissesStore.Deleted.Should().ContainSingle().Which.Should().Be(podcast.Id);
        harness.MissesStore.Upserted.Should().BeEmpty();
    }
}
