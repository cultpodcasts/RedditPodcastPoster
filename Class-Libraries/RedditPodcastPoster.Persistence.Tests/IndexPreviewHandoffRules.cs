using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Persistence.Lookups;
using RedditPodcastPoster.Persistence.Providers;

namespace RedditPodcastPoster.Persistence.Tests;

/// <summary>
/// #1656 / #1655: the backlog preview keeps the episodes it found in LookUps so the confirm saves them without walking
/// the catalogue again. A catalogue can be larger than one Cosmos document, so the episodes span chunk documents under a
/// header that is written last and expires with a ttl.
/// </summary>
public class IndexPreviewHandoffRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly JsonSerializerOptionsProvider _optionsProvider = new();
    private readonly Dictionary<string, object> _documents = new();
    private readonly List<string> _writeOrder = [];
    private readonly Mock<Container> _container = new();

    public IndexPreviewHandoffRules()
    {
        ArrangeContainer<IndexPreviewHandoff>();
        ArrangeContainer<IndexPreviewHandoffChunk>();
        _container
            .Setup(c => c.DeleteItemAsync<object>(
                It.IsAny<string>(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .Returns((string id, PartitionKey _, ItemRequestOptions? _, CancellationToken _) =>
            {
                if (!_documents.Remove(id))
                {
                    throw NotFound();
                }

                return Task.FromResult(Mock.Of<ItemResponse<object>>());
            });
    }

    private static CosmosException NotFound() => new("synthetic", HttpStatusCode.NotFound, 0, string.Empty, 0);

    private void ArrangeContainer<T>() where T : CosmosSelector
    {
        _container
            .Setup(c => c.UpsertItemAsync(
                It.IsAny<T>(), It.IsAny<PartitionKey?>(), It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .Returns((T item, PartitionKey? _, ItemRequestOptions? _, CancellationToken _) =>
            {
                _documents[item.Id.ToString()] = item;
                _writeOrder.Add(typeof(T).Name);
                return Task.FromResult(Mock.Of<ItemResponse<T>>(r => r.Resource == item));
            });
        _container
            .Setup(c => c.ReadItemAsync<T>(
                It.IsAny<string>(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .Returns((string id, PartitionKey _, ItemRequestOptions? _, CancellationToken _) =>
                _documents.TryGetValue(id, out var item) && item is T typed
                    ? Task.FromResult(Mock.Of<ItemResponse<T>>(r => r.Resource == typed))
                    : throw NotFound());
    }

    private IndexPreviewHandoffStore CreateStore() =>
        new(_container.Object, _optionsProvider, NullLogger<IndexPreviewHandoffStore>.Instance);

    private List<Episode> CreateEpisodes(int count) =>
        Enumerable.Range(0, count)
            .Select(_ => _fixture.CreateSpotifyCatalogueEpisode(b => b.WithDuration(_fixture.CreateDuration())))
            .ToList();

    [Fact(DisplayName =
        "The hand-off header and every chunk have ids that differ from the podcast id and from each other, because LookUps and the Episodes container must never collide on the podcast's own id.")]
    public void ids_never_collide_with_the_podcast_or_each_other()
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();

        // Act
        var ids = new[]
        {
            podcastId,
            IndexPreviewHandoff.IdFor(podcastId),
            IndexPreviewHandoff.ChunkIdFor(podcastId, 0),
            IndexPreviewHandoff.ChunkIdFor(podcastId, 1),
            IndexPreviewHandoff.ChunkIdFor(podcastId, 2)
        };

        // Assert
        ids.Should().OnlyHaveUniqueItems();
        IndexPreviewHandoff.IdFor(podcastId).Should().Be(IndexPreviewHandoff.IdFor(podcastId));
    }

    [Fact(DisplayName =
        "The header and a chunk write ttl (not timeToLiveSeconds) with the hand-off lifetime and carry their own model-type discriminators, because Cosmos only expires an item on the property named ttl and the selector reads type.")]
    public void documents_write_ttl_and_their_discriminators()
    {
        // Arrange
        var options = _optionsProvider.GetJsonSerializerOptions();
        var header = new IndexPreviewHandoff { Id = _fixture.CreateGuid() };
        var chunk = new IndexPreviewHandoffChunk { Id = _fixture.CreateGuid(), Episodes = CreateEpisodes(1) };

        // Act
        var storedHeader = JsonSerializer.SerializeToNode(header, options)!.AsObject();
        var storedChunk = JsonSerializer.SerializeToNode(chunk, options)!.AsObject();

        // Assert
        storedHeader["ttl"]!.GetValue<int>().Should().Be(IndexPreviewHandoff.LifetimeSeconds);
        storedChunk["ttl"]!.GetValue<int>().Should().Be(IndexPreviewHandoff.LifetimeSeconds);
        storedHeader.ContainsKey("timeToLiveSeconds").Should().BeFalse();
        storedHeader["type"]!.GetValue<string>().Should().Be(nameof(ModelType.IndexPreviewHandoff));
        storedChunk["type"]!.GetValue<string>().Should().Be(nameof(ModelType.IndexPreviewHandoffChunk));
    }

    [Fact(DisplayName =
        "Splitting previewed episodes keeps their order, keeps every chunk under the byte budget, and splits a larger set into more than one chunk, because no Cosmos document may near its size limit however large the catalogue is.")]
    public void chunker_keeps_order_and_respects_the_budget()
    {
        // Arrange
        var options = _optionsProvider.GetJsonSerializerOptions();
        var episodes = CreateEpisodes(7);
        var sizes = episodes.ToDictionary(
            x => x.Id, x => JsonSerializer.SerializeToUtf8Bytes(x, options).Length);
        var budget = sizes.Values.Max() * 2;

        // Act
        var chunks = IndexPreviewHandoffChunker.Split(episodes, options, budget);

        // Assert
        chunks.Count.Should().BeGreaterThan(1);
        chunks.SelectMany(x => x).Select(x => x.Id).Should().Equal(episodes.Select(x => x.Id));
        chunks.Should().OnlyContain(chunk => chunk.Sum(x => sizes[x.Id]) <= budget);
    }

    [Fact(DisplayName =
        "An episode larger than the byte budget gets a chunk of its own and is never dropped, because losing a previewed episode would make the confirm save fewer than the curator was told.")]
    public void chunker_never_drops_an_oversize_episode()
    {
        // Arrange
        var options = _optionsProvider.GetJsonSerializerOptions();
        var episodes = CreateEpisodes(3);

        // Act
        var chunks = IndexPreviewHandoffChunker.Split(episodes, options, maxChunkBytes: 1);

        // Assert
        chunks.Select(x => x.Single().Id).Should().Equal(episodes.Select(x => x.Id));
    }

    [Fact(DisplayName =
        "A previewed set with no episodes has no chunks, because a preview that found nothing still hands over an empty set so the confirm skips the walk.")]
    public void chunker_of_nothing_is_no_chunks()
    {
        // Arrange
        var options = _optionsProvider.GetJsonSerializerOptions();

        // Act
        var chunks = IndexPreviewHandoffChunker.Split([], options);

        // Assert
        chunks.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Saving then reading a hand-off returns the same episodes in the same order with the counts and expiry, and writes every chunk before the header, because a header that exists must describe a complete set.")]
    public async Task saved_handoff_reads_back_complete_and_writes_the_header_last()
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();
        var now = DomainTestFixture.UtcToday;
        var episodes = CreateEpisodes(4);
        var sut = CreateStore();

        // Act
        var expires = await sut.Save(podcastId, episodes, 3, 1, now);
        var read = await sut.TryGet(podcastId, now.AddMinutes(1));

        // Assert
        expires.Should().Be(now.AddSeconds(IndexPreviewHandoff.LifetimeSeconds));
        read.Should().NotBeNull();
        read!.Episodes.Select(x => x.Id).Should().Equal(episodes.Select(x => x.Id));
        read.NewEpisodeCount.Should().Be(3);
        read.IgnoredEpisodeCount.Should().Be(1);
        read.ExpiresUtc.Should().Be(expires);
        _writeOrder.Last().Should().Be(nameof(IndexPreviewHandoff));
        _writeOrder.Take(_writeOrder.Count - 1).Should().OnlyContain(x => x == nameof(IndexPreviewHandoffChunk));
    }

    [Fact(DisplayName =
        "Reading a hand-off after its expiry answers nothing, because a snapshot older than its lifetime must not be mistaken for the catalogue's current state while Cosmos has yet to remove it.")]
    public async Task expired_handoff_reads_as_absent()
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();
        var now = DomainTestFixture.UtcToday;
        var sut = CreateStore();
        await sut.Save(podcastId, CreateEpisodes(2), 2, 0, now);

        // Act
        var read = await sut.TryGet(podcastId, now.AddSeconds(IndexPreviewHandoff.LifetimeSeconds));

        // Assert
        read.Should().BeNull();
    }

    [Fact(DisplayName =
        "Reading a hand-off whose chunk is missing answers nothing, because a partial set would make the confirm save fewer episodes than it was told about.")]
    public async Task handoff_with_a_missing_chunk_reads_as_absent()
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();
        var now = DomainTestFixture.UtcToday;
        var sut = CreateStore();
        await sut.Save(podcastId, CreateEpisodes(2), 2, 0, now);
        _documents.Remove(IndexPreviewHandoff.ChunkIdFor(podcastId, 0).ToString());

        // Act
        var read = await sut.TryGet(podcastId, now.AddMinutes(1));

        // Assert
        read.Should().BeNull();
    }

    [Fact(DisplayName =
        "Reading a hand-off whose chunk belongs to a different preview answers nothing, because a chunk left by an earlier preview must never be read as part of a newer one.")]
    public async Task handoff_with_a_chunk_from_another_preview_reads_as_absent()
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();
        var now = DomainTestFixture.UtcToday;
        var sut = CreateStore();
        await sut.Save(podcastId, CreateEpisodes(2), 2, 0, now);
        var chunk = (IndexPreviewHandoffChunk) _documents[IndexPreviewHandoff.ChunkIdFor(podcastId, 0).ToString()];
        chunk.AttemptId = _fixture.CreateGuid();

        // Act
        var read = await sut.TryGet(podcastId, now.AddMinutes(1));

        // Assert
        read.Should().BeNull();
    }

    [Fact(DisplayName =
        "A newer preview replaces the earlier hand-off of the podcast, because there is one hand-off per podcast and the confirm must save what the latest count described.")]
    public async Task newer_preview_replaces_the_earlier_handoff()
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();
        var now = DomainTestFixture.UtcToday;
        var sut = CreateStore();
        await sut.Save(podcastId, CreateEpisodes(2), 2, 0, now);
        var latest = CreateEpisodes(1);

        // Act
        await sut.Save(podcastId, latest, 1, 0, now.AddMinutes(1));
        var read = await sut.TryGet(podcastId, now.AddMinutes(2));

        // Assert
        read!.Episodes.Select(x => x.Id).Should().Equal(latest.Select(x => x.Id));
    }

    [Fact(DisplayName =
        "Deleting a hand-off removes its header and chunks, and deleting one that does not exist is not an error, because a confirm discards what it used and a retry may find nothing.")]
    public async Task delete_removes_the_handoff_and_tolerates_a_missing_one()
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();
        var now = DomainTestFixture.UtcToday;
        var sut = CreateStore();
        await sut.Save(podcastId, CreateEpisodes(2), 2, 0, now);

        // Act
        await sut.Delete(podcastId);
        var deleteAgain = () => sut.Delete(podcastId);

        // Assert
        _documents.Should().BeEmpty();
        await deleteAgain.Should().NotThrowAsync();
        (await sut.TryGet(podcastId, now.AddMinutes(1))).Should().BeNull();
    }

    [Fact(DisplayName =
        "A hand-off of no episodes saves a header with no chunks and reads back empty, because a preview that found nothing must let the confirm skip the walk.")]
    public async Task empty_handoff_round_trips()
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();
        var now = DomainTestFixture.UtcToday;
        var sut = CreateStore();

        // Act
        await sut.Save(podcastId, [], 0, 0, now);
        var read = await sut.TryGet(podcastId, now.AddMinutes(1));

        // Assert
        read.Should().NotBeNull();
        read!.Episodes.Should().BeEmpty();
        _writeOrder.Should().Equal(nameof(IndexPreviewHandoff));
    }

    [Fact(DisplayName =
        "A chunk of episodes round-trips through the Cosmos serializer with each episode's id, title and podcast id intact, because the confirm saves the deserialized episodes as the catalogue would have stored them.")]
    public void chunk_episodes_round_trip_through_the_cosmos_serializer()
    {
        // Arrange
        var options = _optionsProvider.GetJsonSerializerOptions();
        var episodes = CreateEpisodes(2);
        var podcastId = _fixture.CreateGuid();
        episodes.ForEach(x => x.PodcastId = podcastId);
        var chunk = new IndexPreviewHandoffChunk
        {
            Id = IndexPreviewHandoff.ChunkIdFor(podcastId, 0),
            PodcastId = podcastId,
            Episodes = episodes
        };

        // Act
        var json = JsonSerializer.Serialize(chunk, options);
        var read = JsonSerializer.Deserialize<IndexPreviewHandoffChunk>(json, options)!;

        // Assert
        JsonNode.Parse(json)!["episodes"]!.AsArray().Count.Should().Be(2);
        read.Episodes.Select(x => x.Id).Should().Equal(episodes.Select(x => x.Id));
        read.Episodes.Select(x => x.Title).Should().Equal(episodes.Select(x => x.Title));
        read.Episodes.Should().OnlyContain(x => x.PodcastId == podcastId);
    }
}
