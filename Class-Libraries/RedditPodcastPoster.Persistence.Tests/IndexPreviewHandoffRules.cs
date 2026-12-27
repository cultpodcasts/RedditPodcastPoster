using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Factories;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Persistence.Extensions;
using RedditPodcastPoster.Persistence.Providers;
using RedditPodcastPoster.Persistence.Repositories;

namespace RedditPodcastPoster.Persistence.Tests;

/// <summary>
/// #1656 / #1655: the backlog preview keeps the episodes it found in the dedicated <c>IndexPreviewHandoffs</c>
/// container so the confirm saves them without walking the catalogue again. A catalogue can be larger than one Cosmos
/// document, so the episodes span chunk documents under a header that is written last and expires with a 10-minute ttl.
/// </summary>
public class IndexPreviewHandoffRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly JsonSerializerOptionsProvider _optionsProvider = new();
    private readonly Dictionary<string, object> _documents = new();
    private readonly Dictionary<string, string> _etags = new();
    private readonly List<string> _writeOrder = [];
    private readonly Mock<Container> _container = new();
    private Action<IndexPreviewHandoff>? _afterHeaderUpsert;
    private Action<string>? _beforeChunkDelete;

    public IndexPreviewHandoffRules()
    {
        ArrangeContainer<IndexPreviewHandoff>();
        ArrangeContainer<IndexPreviewHandoffChunk>();
        _container
            .Setup(c => c.DeleteItemAsync<object>(
                It.IsAny<string>(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .Returns((string id, PartitionKey _, ItemRequestOptions? options, CancellationToken _) =>
            {
                if (id.Length > 0)
                {
                    _beforeChunkDelete?.Invoke(id);
                }

                if (!_documents.ContainsKey(id))
                {
                    throw CosmosStatus(HttpStatusCode.NotFound);
                }

                if (options?.IfMatchEtag != null &&
                    _etags.TryGetValue(id, out var currentEtag) &&
                    options.IfMatchEtag != currentEtag)
                {
                    throw CosmosStatus(HttpStatusCode.PreconditionFailed);
                }

                _documents.Remove(id);
                _etags.Remove(id);
                return Task.FromResult(Mock.Of<ItemResponse<object>>());
            });
    }

    private static CosmosException CosmosStatus(HttpStatusCode status) =>
        new("synthetic", status, 0, string.Empty, 0);

    private void ArrangeContainer<T>() where T : CosmosSelector
    {
        _container
            .Setup(c => c.UpsertItemAsync(
                It.IsAny<T>(), It.IsAny<PartitionKey?>(), It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .Returns((T item, PartitionKey? _, ItemRequestOptions? _, CancellationToken _) =>
            {
                var id = item.Id.ToString();
                var etag = _fixture.CreateGuid().ToString("N");
                _documents[id] = item;
                _etags[id] = etag;
                _writeOrder.Add(typeof(T).Name);
                if (item is IndexPreviewHandoff header)
                {
                    _afterHeaderUpsert?.Invoke(header);
                }

                return Task.FromResult(Mock.Of<ItemResponse<T>>(r => r.Resource == item && r.ETag == etag));
            });
        _container
            .Setup(c => c.ReadItemAsync<T>(
                It.IsAny<string>(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .Returns((string id, PartitionKey _, ItemRequestOptions? _, CancellationToken _) =>
                _documents.TryGetValue(id, out var item) && item is T typed
                    ? Task.FromResult(Mock.Of<ItemResponse<T>>(r =>
                        r.Resource == typed && r.ETag == _etags.GetValueOrDefault(id)))
                    : throw CosmosStatus(HttpStatusCode.NotFound));
    }

    private IndexPreviewHandoffStore CreateStore(int maxChunkBytes = IndexPreviewHandoffChunk.MaxChunkBytes) =>
        new(_container.Object, _optionsProvider, NullLogger<IndexPreviewHandoffStore>.Instance, maxChunkBytes);

    private List<Episode> CreateEpisodes(int count) =>
        Enumerable.Range(0, count)
            .Select(_ => _fixture.CreateSpotifyCatalogueEpisode(b => b.WithDuration(_fixture.CreateDuration())))
            .ToList();

    [Fact(DisplayName =
        "The hand-off header and every chunk have ids that differ from the podcast id and from each other, because header and chunk documents in IndexPreviewHandoffs must never collide.")]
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
        "ChunkIdFor rejects negative indices and int.MaxValue, because -1 would collide with the header id and int.MaxValue overflows.")]
    public void chunk_id_for_rejects_out_of_range_indices()
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();

        // Act
        var negative = () => IndexPreviewHandoff.ChunkIdFor(podcastId, -1);
        var max = () => IndexPreviewHandoff.ChunkIdFor(podcastId, int.MaxValue);

        // Assert
        negative.Should().Throw<ArgumentOutOfRangeException>();
        max.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact(DisplayName =
        "The header and a chunk write ttl of 600 seconds (10 minutes, not timeToLiveSeconds), carry their own model-type discriminators, and omit fileKey, because Cosmos only expires an item on ttl, the selector reads type, and ephemeral operational state is not IFileKeyed.")]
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
        IndexPreviewHandoff.LifetimeSeconds.Should().Be(600);
        storedHeader["ttl"]!.GetValue<int>().Should().Be(600);
        storedChunk["ttl"]!.GetValue<int>().Should().Be(600);
        storedHeader.ContainsKey("timeToLiveSeconds").Should().BeFalse();
        storedHeader.ContainsKey("fileKey").Should().BeFalse();
        storedChunk.ContainsKey("fileKey").Should().BeFalse();
        storedHeader["type"]!.GetValue<string>().Should().Be(nameof(ModelType.IndexPreviewHandoff));
        storedChunk["type"]!.GetValue<string>().Should().Be(nameof(ModelType.IndexPreviewHandoffChunk));
    }

    [Fact(DisplayName =
        "IIndexPreviewHandoffStore is wired to CreateIndexPreviewHandoffsContainer and never CreateLookUpsContainer, because ephemeral preview state must live in its dedicated TTL container rather than LookUps.")]
    public void store_uses_the_dedicated_index_preview_handoffs_container()
    {
        // Arrange
        var mocker = new AutoMocker();
        var factory = mocker.GetMock<ICosmosDbContainerFactory>();
        factory.Setup(f => f.CreateIndexPreviewHandoffsContainer()).Returns(_container.Object);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRepositories();
        var existingFactory = services.First(d => d.ServiceType == typeof(ICosmosDbContainerFactory));
        services.Remove(existingFactory);
        services.AddSingleton(factory.Object);
        using var provider = services.BuildServiceProvider();

        // Act
        var store = provider.GetRequiredService<IIndexPreviewHandoffStore>();

        // Assert
        store.Should().BeOfType<IndexPreviewHandoffStore>();
        factory.Verify(f => f.CreateIndexPreviewHandoffsContainer(), Times.Once);
        factory.Verify(f => f.CreateLookUpsContainer(), Times.Never);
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
        "Saving then reading a hand-off returns the same episodes in the same order with the counts, attempt id and expiry, and writes every chunk before the header, because a header that exists must describe a complete set.")]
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
        read!.AttemptId.Should().NotBeEmpty();
        read.Episodes.Select(x => x.Id).Should().Equal(episodes.Select(x => x.Id));
        read.NewEpisodeCount.Should().Be(3);
        read.IgnoredEpisodeCount.Should().Be(1);
        read.ExpiresUtc.Should().Be(expires);
        _writeOrder.Last().Should().Be(nameof(IndexPreviewHandoff));
        _writeOrder.Take(_writeOrder.Count - 1).Should().OnlyContain(x => x == nameof(IndexPreviewHandoffChunk));
    }

    [Fact(DisplayName =
        "A multi-chunk hand-off writes every chunk before the header and reads back all episodes in order, because a large catalogue spans multiple chunk documents.")]
    public async Task multi_chunk_handoff_round_trips_and_writes_header_last()
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();
        var now = DomainTestFixture.UtcToday;
        var options = _optionsProvider.GetJsonSerializerOptions();
        var episodes = CreateEpisodes(5);
        var maxEpisodeBytes = episodes.Max(x => JsonSerializer.SerializeToUtf8Bytes(x, options).Length);
        var sut = CreateStore(maxChunkBytes: maxEpisodeBytes * 2);

        // Act
        await sut.Save(podcastId, episodes, 5, 0, now);
        var read = await sut.TryGet(podcastId, now.AddMinutes(1));

        // Assert
        var header = (IndexPreviewHandoff) _documents[IndexPreviewHandoff.IdFor(podcastId).ToString()];
        header.ChunkCount.Should().BeGreaterThan(1);
        read.Should().NotBeNull();
        read!.Episodes.Select(x => x.Id).Should().Equal(episodes.Select(x => x.Id));
        _writeOrder.Last().Should().Be(nameof(IndexPreviewHandoff));
        _writeOrder.Take(_writeOrder.Count - 1).Should().OnlyContain(x => x == nameof(IndexPreviewHandoffChunk));
    }

    [Fact(DisplayName =
        "Replacing a multi-chunk hand-off with a smaller one removes the unreferenced tail chunks and reads back only the latest episodes, because stale chunks should not accumulate.")]
    public async Task shrinking_replacement_deletes_unreferenced_tail_chunks()
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();
        var now = DomainTestFixture.UtcToday;
        var options = _optionsProvider.GetJsonSerializerOptions();
        var many = CreateEpisodes(5);
        var maxEpisodeBytes = many.Max(x => JsonSerializer.SerializeToUtf8Bytes(x, options).Length);
        var sut = CreateStore(maxChunkBytes: maxEpisodeBytes * 2);
        await sut.Save(podcastId, many, 5, 0, now);
        var previousChunkCount = ((IndexPreviewHandoff) _documents[IndexPreviewHandoff.IdFor(podcastId).ToString()]).ChunkCount;
        var single = CreateEpisodes(1);

        // Act
        await sut.Save(podcastId, single, 1, 0, now.AddMinutes(1));
        var read = await sut.TryGet(podcastId, now.AddMinutes(2));

        // Assert
        previousChunkCount.Should().BeGreaterThan(1);
        read!.Episodes.Select(x => x.Id).Should().Equal(single.Select(x => x.Id));
        _documents.ContainsKey(IndexPreviewHandoff.ChunkIdFor(podcastId, 0).ToString()).Should().BeTrue();
        for (var i = 1; i < previousChunkCount; i++)
        {
            _documents.ContainsKey(IndexPreviewHandoff.ChunkIdFor(podcastId, i).ToString()).Should().BeFalse();
        }
    }

    [Fact(DisplayName =
        "When a concurrent larger preview overwrites the hand-off and tail chunks before a shrinking save cleans up, the shrinking save leaves the newer preview's chunks intact.")]
    public async Task shrinking_save_does_not_delete_a_concurrent_larger_previews_chunks()
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();
        var now = DomainTestFixture.UtcToday;
        var options = _optionsProvider.GetJsonSerializerOptions();
        var initial = CreateEpisodes(5);
        var maxEpisodeBytes = initial.Max(x => JsonSerializer.SerializeToUtf8Bytes(x, options).Length);
        var sut = CreateStore(maxChunkBytes: maxEpisodeBytes * 2);
        await sut.Save(podcastId, initial, 5, 0, now);

        var smaller = CreateEpisodes(1);
        var newerAttemptId = _fixture.CreateGuid();
        _afterHeaderUpsert = _ =>
        {
            _afterHeaderUpsert = null;
            // Concurrent larger preview writes chunk 0..2 and header before the shrinking save cleans up tail chunks.
            for (var index = 0; index < 3; index++)
            {
                var chunkId = IndexPreviewHandoff.ChunkIdFor(podcastId, index);
                _documents[chunkId.ToString()] = new IndexPreviewHandoffChunk
                {
                    Id = chunkId,
                    PodcastId = podcastId,
                    AttemptId = newerAttemptId,
                    Index = index,
                    Episodes = CreateEpisodes(1)
                };
                _etags[chunkId.ToString()] = _fixture.CreateGuid().ToString("N");
            }

            var headerId = IndexPreviewHandoff.IdFor(podcastId);
            _documents[headerId.ToString()] = new IndexPreviewHandoff
            {
                Id = headerId,
                PodcastId = podcastId,
                AttemptId = newerAttemptId,
                CreatedUtc = now.AddMinutes(2),
                ExpiresUtc = now.AddMinutes(2).AddSeconds(IndexPreviewHandoff.LifetimeSeconds),
                NewEpisodeCount = 3,
                EpisodeCount = 3,
                ChunkCount = 3
            };
            _etags[headerId.ToString()] = _fixture.CreateGuid().ToString("N");
        };

        // Act
        await sut.Save(podcastId, smaller, 1, 0, now.AddMinutes(1));
        var read = await sut.TryGet(podcastId, now.AddMinutes(2));

        // Assert
        read.Should().NotBeNull();
        read!.AttemptId.Should().Be(newerAttemptId);
        read.Episodes.Should().HaveCount(3);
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
        "Reading a hand-off whose assembled episode count does not match the header answers nothing, because partial or extra episodes must never be indexed silently.")]
    public async Task handoff_with_episode_count_mismatch_reads_as_absent()
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();
        var now = DomainTestFixture.UtcToday;
        var sut = CreateStore();
        await sut.Save(podcastId, CreateEpisodes(2), 2, 0, now);
        var header = (IndexPreviewHandoff) _documents[IndexPreviewHandoff.IdFor(podcastId).ToString()];
        header.EpisodeCount += 1;

        // Act
        var read = await sut.TryGet(podcastId, now.AddMinutes(1));

        // Assert
        read.Should().BeNull();
    }

    [Theory(DisplayName =
        "Reading a hand-off with corrupted header or chunk metadata answers nothing without throwing, because a malformed IndexPreviewHandoffs document is treated as an absent hand-off and the confirm answers PreviewExpired (or discovers when no preview is required) instead of failing.")]
    [InlineData("negative-episode-count")]
    [InlineData("negative-chunk-count")]
    [InlineData("header-podcast-mismatch")]
    [InlineData("chunk-podcast-mismatch")]
    [InlineData("chunk-index-mismatch")]
    public async Task handoff_with_invalid_metadata_reads_as_absent(string corruption)
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();
        var now = DomainTestFixture.UtcToday;
        var sut = CreateStore();
        await sut.Save(podcastId, CreateEpisodes(2), 2, 0, now);
        var header = (IndexPreviewHandoff) _documents[IndexPreviewHandoff.IdFor(podcastId).ToString()];
        var chunk = (IndexPreviewHandoffChunk) _documents[IndexPreviewHandoff.ChunkIdFor(podcastId, 0).ToString()];
        switch (corruption)
        {
            case "negative-episode-count":
                header.EpisodeCount = -1;
                break;
            case "negative-chunk-count":
                header.ChunkCount = -1;
                break;
            case "header-podcast-mismatch":
                header.PodcastId = _fixture.CreateGuid();
                break;
            case "chunk-podcast-mismatch":
                chunk.PodcastId = _fixture.CreateGuid();
                break;
            case "chunk-index-mismatch":
                chunk.Index = 99;
                break;
        }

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
        "Deleting a hand-off removes its header and all of its chunks across a multi-chunk hand-off, and deleting a missing one is not an error, because a confirm discards what it used and a retry may find nothing.")]
    public async Task delete_removes_multi_chunk_handoff_and_tolerates_a_missing_one()
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();
        var now = DomainTestFixture.UtcToday;
        var options = _optionsProvider.GetJsonSerializerOptions();
        var episodes = CreateEpisodes(5);
        var maxEpisodeBytes = episodes.Max(x => JsonSerializer.SerializeToUtf8Bytes(x, options).Length);
        var sut = CreateStore(maxChunkBytes: maxEpisodeBytes * 2);
        await sut.Save(podcastId, episodes, 5, 0, now);
        var snapshot = (await sut.TryGet(podcastId, now.AddMinutes(1)))!;

        // Act
        await sut.Delete(podcastId, snapshot.AttemptId);
        var deleteAgain = () => sut.Delete(podcastId, snapshot.AttemptId);

        // Assert
        _documents.Should().BeEmpty();
        await deleteAgain.Should().NotThrowAsync();
        (await sut.TryGet(podcastId, now.AddMinutes(1))).Should().BeNull();
    }

    [Fact(DisplayName =
        "Deleting a hand-off with an older attempt id leaves a newer preview's live hand-off intact, because a completing confirm must never remove a preview saved after it started.")]
    public async Task deleting_with_stale_attempt_id_leaves_newer_handoff_intact()
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();
        var now = DomainTestFixture.UtcToday;
        var sut = CreateStore();
        await sut.Save(podcastId, CreateEpisodes(2), 2, 0, now);
        var older = (await sut.TryGet(podcastId, now.AddMinutes(1)))!;
        var newerEpisodes = CreateEpisodes(3);
        await sut.Save(podcastId, newerEpisodes, 3, 0, now.AddMinutes(2));

        // Act
        await sut.Delete(podcastId, older.AttemptId);
        var live = await sut.TryGet(podcastId, now.AddMinutes(3));

        // Assert
        live.Should().NotBeNull();
        live!.AttemptId.Should().NotBe(older.AttemptId);
        live.Episodes.Select(x => x.Id).Should().Equal(newerEpisodes.Select(x => x.Id));
    }

    [Fact(DisplayName =
        "When a newer preview replaces chunks right after an older delete removed the older header, the older delete leaves the newer preview's chunks intact via If-Match and attempt-id checks.")]
    public async Task delete_does_not_remove_chunks_written_by_a_concurrent_newer_preview()
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();
        var now = DomainTestFixture.UtcToday;
        var sut = CreateStore();
        await sut.Save(podcastId, CreateEpisodes(2), 2, 0, now);
        var snapshot = (await sut.TryGet(podcastId, now.AddMinutes(1)))!;
        var headerId = IndexPreviewHandoff.IdFor(podcastId).ToString();
        var chunk0Id = IndexPreviewHandoff.ChunkIdFor(podcastId, 0).ToString();
        var concurrentAttemptId = _fixture.CreateGuid();
        var newerEpisodes = CreateEpisodes(1);
        _beforeChunkDelete = id =>
        {
            if (id == chunk0Id && !_documents.ContainsKey(headerId))
            {
                _beforeChunkDelete = null;
                _documents[chunk0Id] = new IndexPreviewHandoffChunk
                {
                    Id = IndexPreviewHandoff.ChunkIdFor(podcastId, 0),
                    PodcastId = podcastId,
                    AttemptId = concurrentAttemptId,
                    Index = 0,
                    Episodes = newerEpisodes
                };
                _etags[chunk0Id] = _fixture.CreateGuid().ToString("N");
            }
        };

        // Act
        await sut.Delete(podcastId, snapshot.AttemptId);

        // Assert
        _documents.Should().ContainKey(chunk0Id);
        ((IndexPreviewHandoffChunk) _documents[chunk0Id]).AttemptId.Should().Be(concurrentAttemptId);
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

    [Fact(DisplayName =
        "Retain extends the hand-off of the named attempt (chunks first, header last) so a backlog-confirm job can " +
        "still read every episode after the 10-minute preview lifetime, and returns the new expiry.")]
    public async Task retain_extends_header_and_chunks_beyond_the_preview_lifetime()
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();
        var now = _fixture.Create<DateTime>().ToUniversalTime();
        var episodes = CreateEpisodes(6);
        var maxEpisodeBytes = JsonSerializer.SerializeToUtf8Bytes(episodes[0], _optionsProvider.GetJsonSerializerOptions()).Length;
        var sut = CreateStore(maxChunkBytes: maxEpisodeBytes * 2);
        await sut.Save(podcastId, episodes, 6, 0, now);
        var attempt = (await sut.Peek(podcastId, now))!.AttemptId;
        _writeOrder.Clear();

        // Act
        var expires = await sut.Retain(podcastId, attempt, now.AddMinutes(1), TimeSpan.FromHours(2));
        var later = await sut.TryGet(podcastId, now.AddMinutes(30));

        // Assert
        expires.Should().Be(now.AddMinutes(1).AddHours(2));
        later.Should().NotBeNull();
        later!.Episodes.Should().HaveCount(6);
        _writeOrder.Last().Should().Be(nameof(IndexPreviewHandoff), "the header is written last");
        _writeOrder.Take(_writeOrder.Count - 1).Should().OnlyContain(x => x == nameof(IndexPreviewHandoffChunk));
        ((IndexPreviewHandoff)_documents[IndexPreviewHandoff.IdFor(podcastId).ToString()])
            .TimeToLiveSeconds.Should().Be(2 * 60 * 60);
        ((IndexPreviewHandoffChunk)_documents[IndexPreviewHandoff.ChunkIdFor(podcastId, 0).ToString()])
            .TimeToLiveSeconds.Should().Be(2 * 60 * 60);
    }

    [Fact(DisplayName =
        "Retain answers null and changes nothing when the hand-off is missing, expired or belongs to another attempt, " +
        "and never shortens a longer expiry, because a job must not resurrect or cut short a different preview.")]
    public async Task retain_never_resurrects_or_shortens()
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();
        var now = _fixture.Create<DateTime>().ToUniversalTime();
        var sut = CreateStore();
        var missing = await sut.Retain(podcastId, _fixture.CreateGuid(), now, TimeSpan.FromHours(1));
        var savedExpiry = await sut.Save(podcastId, CreateEpisodes(2), 2, 0, now);
        var attempt = (await sut.Peek(podcastId, now))!.AttemptId;

        // Act
        var otherAttempt = await sut.Retain(podcastId, _fixture.CreateGuid(), now, TimeSpan.FromHours(1));
        var shorter = await sut.Retain(podcastId, attempt, now, TimeSpan.FromSeconds(30));
        var expired = await sut.Retain(podcastId, attempt, now.AddMinutes(11), TimeSpan.FromHours(1));

        // Assert
        missing.Should().BeNull();
        otherAttempt.Should().BeNull();
        shorter.Should().Be(savedExpiry);
        expired.Should().BeNull();
    }

    [Fact(DisplayName =
        "Peek answers the live hand-off's attempt and episode count from the header alone (no chunk reads), and null " +
        "when none exists or it has expired, because the confirm answers previewExpired from one point read.")]
    public async Task peek_reads_only_the_header()
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();
        var now = _fixture.Create<DateTime>().ToUniversalTime();
        var sut = CreateStore();
        var none = await sut.Peek(podcastId, now);
        await sut.Save(podcastId, CreateEpisodes(3), 3, 1, now);
        _container.Invocations.Clear();

        // Act
        var live = await sut.Peek(podcastId, now.AddMinutes(1));
        var expired = await sut.Peek(podcastId, now.AddMinutes(11));

        // Assert
        none.Should().BeNull();
        live.Should().NotBeNull();
        live!.EpisodeCount.Should().Be(3);
        live.NewEpisodeCount.Should().Be(3);
        live.IgnoredEpisodeCount.Should().Be(1);
        expired.Should().BeNull();
        _container.Invocations.Should().OnlyContain(i => i.Method.Name == nameof(Container.ReadItemAsync));
        _container.Invocations.Should().HaveCount(2, "one header read per Peek, no chunk reads");
    }
}
