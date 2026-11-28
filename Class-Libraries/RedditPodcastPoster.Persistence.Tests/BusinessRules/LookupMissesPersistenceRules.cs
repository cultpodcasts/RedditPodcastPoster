using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Providers;

namespace RedditPodcastPoster.Persistence.Tests.BusinessRules;

/// <summary>
/// Index miss memory lives on <see cref="EpisodeLookupMisses"/> (keyed by podcast id), not on Podcast (#1558).
/// Orphan <c>lookupMisses</c> JSON on historic podcast documents is ignored by System.Text.Json.
/// </summary>
public class LookupMissesPersistenceRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly JsonSerializerOptions _options = new JsonSerializerOptionsProvider().GetJsonSerializerOptions();

    [Fact(DisplayName =
        "A podcast document never writes lookupMisses; orphan lookupMisses JSON on a podcast is ignored.")]
    public void podcast_does_not_persist_lookup_misses()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var orphanEpisodeId = _fixture.CreateGuid();
        var withOrphan =
            $"{{\"id\":\"{podcast.Id}\",\"name\":\"specimen\",\"fileKey\":\"specimen\",\"type\":\"podcast\",\"lookupMisses\":[{{\"episodeId\":\"{orphanEpisodeId}\",\"platform\":\"Spotify\",\"lastFullAttemptUtc\":\"{DomainTestFixture.UtcDaysAgo(0):O}\"}}]}}";

        // Act
        var json = JsonSerializer.SerializeToNode(podcast, _options)!.AsObject();
        var restored = JsonSerializer.Deserialize<Podcast>(withOrphan, _options);

        // Assert
        json.ContainsKey("lookupMisses").Should().BeFalse();
        typeof(Podcast).GetProperty("LookupMisses").Should().BeNull();
        restored.Should().NotBeNull();
        restored!.Id.Should().Be(podcast.Id);
    }

    [Fact(DisplayName = "EpisodeLookupMisses rows round-trip on the dedicated miss document.")]
    public void miss_document_round_trips()
    {
        // Arrange
        var document = new EpisodeLookupMisses { Id = _fixture.CreateGuid() };
        var miss = new EpisodeLookupMiss
        {
            EpisodeId = _fixture.CreateGuid(),
            Platform = Service.Spotify,
            NewestCatalogueId = _fixture.CreateSpotifyId(),
            ShowTotal = 42,
            LastFullAttemptUtc = DomainTestFixture.UtcDaysAgo(0)
        };
        document.Misses = [miss];

        // Act
        var json = JsonSerializer.Serialize(document, _options);
        var back = JsonSerializer.Deserialize<EpisodeLookupMisses>(json, _options)!;

        // Assert
        JsonNode.Parse(json)!.AsObject().ContainsKey("misses").Should().BeTrue();
        back.Id.Should().Be(document.Id);
        back.Misses.Should().ContainSingle(m =>
            m.EpisodeId == miss.EpisodeId &&
            m.Platform == miss.Platform &&
            m.NewestCatalogueId == miss.NewestCatalogueId &&
            m.ShowTotal == miss.ShowTotal &&
            m.LastFullAttemptUtc == miss.LastFullAttemptUtc);
    }
}
