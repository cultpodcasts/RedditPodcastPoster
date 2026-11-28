using FluentAssertions;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.EpisodeLookup;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;

namespace RedditPodcastPoster.EpisodeLookup.Tests.Unit;

public class CatalogueLookupMissesTests
{
    private readonly DomainTestFixture _fixture = new();

    [Fact(DisplayName = "Record and clear mutations are isolated per podcast id.")]
    public void Mutations_are_per_podcast()
    {
        // Arrange
        var sut = new CatalogueLookupMisses();
        var podcastA = _fixture.CreateGuid();
        var podcastB = _fixture.CreateGuid();
        var episodeId = _fixture.CreateGuid();

        // Act
        sut.RecordMiss(podcastA, episodeId, Service.Spotify, "a", 1, DomainTestFixture.UtcDaysAgo(0));
        sut.Clear(podcastB, episodeId, Service.Spotify);

        // Assert
        sut.TryGetChanges(podcastA, out var a).Should().BeTrue();
        a.Should().ContainSingle(c => !c.Clear);
        sut.TryGetChanges(podcastB, out var b).Should().BeTrue();
        b.Should().ContainSingle(c => c.Clear);
    }

    [Fact(DisplayName = "Seeded known misses are returned for the same podcast id and empty for others.")]
    public void Seed_exposes_known_misses_per_podcast()
    {
        // Arrange
        var sut = new CatalogueLookupMisses();
        var podcastId = _fixture.CreateGuid();
        var otherPodcastId = _fixture.CreateGuid();
        var miss = new Models.Podcasts.EpisodeLookupMiss
        {
            EpisodeId = _fixture.CreateGuid(),
            Platform = Service.Spotify,
            NewestCatalogueId = _fixture.CreateSpotifyId(),
            ShowTotal = 4,
            LastFullAttemptUtc = DomainTestFixture.UtcDaysAgo(0)
        };

        // Act
        sut.Seed(podcastId, [miss]);

        // Assert
        sut.GetKnown(podcastId).Should().ContainSingle(m => m.EpisodeId == miss.EpisodeId);
        sut.GetKnown(otherPodcastId).Should().BeEmpty();
    }
}
