using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Persistence.Providers;
using RedditPodcastPoster.Persistence.Repositories;

namespace RedditPodcastPoster.Persistence.Tests.BusinessRules;

/// <summary>#1937 (D9): a write that changes nothing does not happen, so the item's <c>_ts</c> does not move.</summary>
public class NoOpWriteSkipRules
{
    private static readonly JsonSerializerOptions Written = new JsonSerializerOptionsProvider().GetJsonSerializerOptions();

    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    /// <summary>The document as the database would return it, with the members the database adds.</summary>
    private void ArrangeStored<T>(T? item, string etag = "v1", Action<JsonObject>? alter = null) where T : class
    {
        var read = _mocker.GetMock<Container>().Setup(c => c.ReadItemAsync<JsonElement>(
            It.IsAny<string>(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(),
            It.IsAny<CancellationToken>()));
        if (item is null)
        {
            read.ThrowsAsync(new CosmosException("synthetic", HttpStatusCode.NotFound, 0, string.Empty, 0));
            return;
        }

        var document = JsonSerializer.SerializeToNode(item, Written)!.AsObject();
        document["_etag"] = etag;
        document["_ts"] = _fixture.Create<uint>();
        document["_rid"] = _fixture.CreateYouTubeId();
        alter?.Invoke(document);
        var response = _mocker.GetMock<ItemResponse<JsonElement>>();
        response.SetupGet(x => x.Resource).Returns(JsonSerializer.SerializeToElement(document, Written));
        read.ReturnsAsync(response.Object);
    }

    private int Writes() => _mocker.GetMock<Container>().Invocations.Count(x =>
        x.Method.Name is nameof(Container.UpsertItemAsync) or nameof(Container.ReplaceItemAsync));

    /// <summary>The podcast repository over the stored Podcasts document, with no news podcast of the same id.</summary>
    private PodcastRepository PodcastRepository() => new(
        _mocker.GetMock<Container>().Object,
        _mocker.GetMock<ILogger<PodcastRepository>>().Object,
        _mocker.GetMock<IFileKeyClaimStore>().Object,
        new AutoMocker().GetMock<Container>().Object,
        _mocker.GetMock<IParentKindTransferLockStore>().Object,
        _mocker.GetMock<IParentKindTransferJobStore>().Object);

    private Episode Episode() => _fixture.CreateStoredEpisode(_fixture.CreatePodcast());

    [Fact(DisplayName =
        "Saving an episode that changes nothing writes nothing, and leaves the homepage count and the podcast alone.")]
    public async Task unchanged_episode_is_not_written()
    {
        // Arrange
        var episode = Episode();
        ArrangeStored(episode);

        // Act
        await _mocker.CreateInstance<EpisodeRepository>().Save(episode);

        // Assert
        Writes().Should().Be(0);
        _mocker.GetMock<ILookupRepository>().Invocations.Should().BeEmpty();
        _mocker.GetMock<IAllPodcastRepository>().Invocations.Should().BeEmpty();
    }

    [Fact(DisplayName = "Saving an episode with a changed field writes it.")]
    public async Task changed_episode_is_written()
    {
        // Arrange
        var episode = Episode();
        ArrangeStored(episode);
        episode.Title = _fixture.CreateTitle(5);

        // Act
        await _mocker.CreateInstance<EpisodeRepository>().Save(episode);

        // Assert
        Writes().Should().Be(1);
    }

    [Fact(DisplayName =
        "A stored document still carrying a retired member is rewritten, although the model read from it is equal.")]
    public async Task retired_member_is_rewritten()
    {
        // Arrange
        var episode = Episode();
        ArrangeStored(episode, alter: document => document["urls"] = new JsonObject());

        // Act
        await _mocker.CreateInstance<EpisodeRepository>().Save(episode);

        // Assert
        Writes().Should().Be(1);
    }

    [Fact(DisplayName = "An item with no stored document is written.")]
    public async Task new_item_is_written()
    {
        // Arrange
        ArrangeStored<Episode>(null);

        // Act
        await _mocker.CreateInstance<EpisodeRepository>().Save(Episode());

        // Assert
        Writes().Should().Be(1);
    }

    [Fact(DisplayName = "A guarded replace that changes nothing writes nothing and succeeds.")]
    public async Task unchanged_replace_is_not_written()
    {
        // Arrange
        var episode = Episode();
        ArrangeStored(episode, "v1");

        // Act
        var replaced = await _mocker.CreateInstance<EpisodeRepository>().TryReplace(episode, "v1");

        // Assert
        replaced.Should().BeTrue();
        Writes().Should().Be(0);
    }

    [Fact(DisplayName =
        "A guarded replace whose ETag is out of date is still sent, so the database refuses it as before.")]
    public async Task stale_etag_is_left_to_the_database()
    {
        // Arrange
        var episode = Episode();
        ArrangeStored(episode, "v2");
        _mocker.GetMock<Container>()
            .Setup(c => c.ReplaceItemAsync(
                It.IsAny<Episode>(), It.IsAny<string>(), It.IsAny<PartitionKey?>(), It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new CosmosException("synthetic", HttpStatusCode.PreconditionFailed, 0, string.Empty, 0));

        // Act
        var replaced = await _mocker.CreateInstance<EpisodeRepository>().TryReplace(episode, "v1");

        // Assert
        replaced.Should().BeFalse();
        Writes().Should().Be(1);
    }

    [Fact(DisplayName = "Saving a film that changes nothing writes nothing.")]
    public async Task unchanged_film_is_not_written()
    {
        // Arrange
        var film = new Film(_fixture.CreateTitle(3)) { Id = _fixture.CreateGuid() };
        ArrangeStored(film);

        // Act
        await _mocker.CreateInstance<FilmRepository>().Save(film);

        // Assert
        Writes().Should().Be(0);
    }

    [Fact(DisplayName =
        "Saving a podcast that changes nothing writes nothing, so its episodes are not refreshed from it again.")]
    public async Task unchanged_podcast_is_not_written()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        ArrangeStored(podcast);

        // Act
        await PodcastRepository().Save(podcast);

        // Assert
        Writes().Should().Be(0);
    }

    [Fact(DisplayName = "Saving a renamed podcast writes it.")]
    public async Task changed_podcast_is_written()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        ArrangeStored(podcast);
        podcast.Name = _fixture.CreateTitle(3);

        // Act
        await PodcastRepository().Save(podcast);

        // Assert
        Writes().Should().Be(1);
    }
}
