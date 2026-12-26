using System.Text.Json;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Persistence.Diagnostics;
using RedditPodcastPoster.Persistence.Providers;
using RedditPodcastPoster.Persistence.Repositories;

namespace RedditPodcastPoster.Persistence.Tests.BusinessRules;

/// <summary>#2147 (slice 0 of #1937): counting saves and unchanged saves without changing what is written.</summary>
public class PlayableWriteProbeRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<(LogLevel Level, string Message)> _log = [];
    private readonly Episode _episode;
    private Episode? _stored;
    private int _writes;

    public PlayableWriteProbeRules()
    {
        _episode = _fixture.CreateStoredEpisode(_fixture.CreatePodcast());
        var container = _mocker.GetMock<Container>();
        container
            .Setup(c => c.ReadItemAsync<Episode>(
                It.IsAny<string>(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Response(_stored!, 1));
        container
            .Setup(c => c.UpsertItemAsync(
                It.IsAny<Episode>(), It.IsAny<PartitionKey?>(), It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .Callback(() => _writes++)
            .ReturnsAsync(() => Response(_episode, 10.5));
    }

    private static ItemResponse<T> Response<T>(T resource, double charge) where T : class =>
        Mock.Of<ItemResponse<T>>(x => x.Resource == resource && x.RequestCharge == charge);

    private static readonly JsonSerializerOptions Written = new JsonSerializerOptionsProvider().GetJsonSerializerOptions();

    /// <summary>The episode as it would be read back from the database.</summary>
    private static Episode Copy(Episode episode) =>
        JsonSerializer.Deserialize<Episode>(JsonSerializer.Serialize(episode, Written), Written)!;

    private ILogger Logger()
    {
        var logger = _mocker.GetMock<ILogger>();
        logger.Setup(x => x.Log(It.IsAny<LogLevel>(), It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(),
                It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()))
            .Callback(new InvocationAction(call =>
                _log.Add(((LogLevel)call.Arguments[0]!, call.Arguments[2]!.ToString()!))));
        return logger.Object;
    }

    private async Task SaveInPass(params Episode[] episodes)
    {
        using var pass = PlayableWriteProbe.Begin("Indexer", Logger());
        foreach (var episode in episodes)
        {
            await _mocker.CreateInstance<EpisodeRepository>().Save(episode);
        }
    }

    [Fact(DisplayName =
        "A save that changes nothing but the database's own stamp is counted as a no-op, and is still written.")]
    public async Task unchanged_save_is_counted_and_written()
    {
        // Arrange
        _stored = Copy(_episode);
        _stored.Timestamp = _episode.Timestamp + 100;

        // Act
        await SaveInPass(_episode);

        // Assert
        _writes.Should().Be(1);
        _log.Should().ContainSingle().Which.Should().Be((LogLevel.Warning,
            $"PlayableWriteProbe task='Indexer' saves='1' noop='1' uncompared='0' ru='10.5' most-written='{_episode.Id}x1'."));
    }

    [Fact(DisplayName = "A save that changes a field is not counted as a no-op; saves and RU are summed per pass.")]
    public async Task changed_save_is_not_a_noop()
    {
        // Arrange
        _stored = Copy(_episode);
        var changed = Copy(_episode);
        changed.Title = _fixture.CreateTitle(5);

        // Act
        await SaveInPass(_episode, changed);

        // Assert
        _log.Should().ContainSingle().Which.Message.Should().Contain("saves='2' noop='1' uncompared='0' ru='21'");
    }

    [Fact(DisplayName =
        "A date-time of unspecified kind equal to the stored UTC one is the same written value, so the save is a no-op.")]
    public async Task unspecified_kind_date_time_is_a_noop()
    {
        // Arrange
        _episode.Created = DateTime.SpecifyKind(DomainTestFixture.UtcAtTime(-2, _fixture.CreateNonMidnightTimeOfDay()),
            DateTimeKind.Unspecified);
        _stored = Copy(_episode);

        // Act
        await SaveInPass(_episode);

        // Assert
        _log.Should().ContainSingle().Which.Message.Should().Contain("noop='1'");
    }

    [Fact(DisplayName =
        "The line names the items written most often in the pass, most first, five at the most.")]
    public async Task most_written_ids_are_named()
    {
        // Arrange
        var films = Enumerable.Range(0, 7)
            .Select(_ => new Film { Id = Guid.NewGuid(), Name = _fixture.CreateTitle(3) })
            .ToArray();
        var repository = _mocker.CreateInstance<FilmRepository>();

        // Act
        using (PlayableWriteProbe.Begin("Indexer", Logger()))
        {
            foreach (var film in films.Append(films[3]).Append(films[3]).Append(films[5]))
            {
                await repository.Save(film);
            }
        }

        // Assert
        var message = _log.Should().ContainSingle().Which.Message;
        message.Should().Contain($"most-written='{films[3].Id}x3,{films[5].Id}x2,");
        message.Split("most-written='")[1].Split(',').Should().HaveCount(5);
    }

    [Fact(DisplayName =
        "A blind save, which reads nothing first, is counted as uncompared and no read is added for the probe.")]
    public async Task blind_save_is_uncompared()
    {
        // Arrange
        var film = new Film { Id = Guid.NewGuid(), Name = _fixture.CreateTitle(3) };

        // Act
        using (PlayableWriteProbe.Begin("Categoriser", Logger()))
        {
            await _mocker.CreateInstance<FilmRepository>().Save(film);
        }

        // Assert
        _log.Should().ContainSingle().Which.Message.Should().Contain("saves='1' noop='0' uncompared='1'");
        _mocker.GetMock<Container>().Invocations
            .Should().NotContain(x => x.Method.Name == nameof(Container.ReadItemAsync));
    }

    [Fact(DisplayName = "A pass that saved nothing logs nothing, and a save outside any pass is not counted.")]
    public async Task nothing_to_report_logs_nothing()
    {
        // Arrange
        _stored = Copy(_episode);
        await _mocker.CreateInstance<EpisodeRepository>().Save(_episode);

        // Act
        using (PlayableWriteProbe.Begin("Indexer", Logger()))
        {
        }

        // Assert
        _log.Should().BeEmpty();
    }
}
