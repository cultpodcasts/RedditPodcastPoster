using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Auditing;
using RedditPodcastPoster.Persistence.Configuration;
using RedditPodcastPoster.Persistence.Providers;
using RedditPodcastPoster.Persistence.Repositories;
using RedditPodcastPoster.Persistence.Writes;

namespace RedditPodcastPoster.Persistence.Tests.BusinessRules;

/// <summary>#1937 slice 4: the audit writer, off by default, appending in the same write as the change.</summary>
public class PlayableAuditWriterRules
{
    private static readonly JsonSerializerOptions Written = new JsonSerializerOptionsProvider().GetJsonSerializerOptions();

    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private Episode? _upserted;

    private PlayableWritePolicy Policy(bool enabled, AuditActor? actor = null)
    {
        _mocker.GetMock<IAuditActorAccessor>().SetupGet(x => x.Current).Returns(actor);
        return new PlayableWritePolicy(
            _mocker.Get<IAuditActorAccessor>(),
            Options.Create(new PlayableAuditOptions { Enabled = enabled }),
            TimeProvider.System,
            _mocker.Get<ILogger<PlayableWritePolicy>>());
    }

    private EpisodeRepository Repository(bool enabled, AuditActor? actor = null)
    {
        _mocker.Use<IPlayableWritePolicy>(Policy(enabled, actor));
        _mocker.GetMock<Container>()
            .Setup(c => c.UpsertItemAsync(
                It.IsAny<Episode>(), It.IsAny<PartitionKey?>(), It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .Callback((Episode item, PartitionKey? _, ItemRequestOptions _, CancellationToken _) => _upserted = item);
        return _mocker.CreateInstance<EpisodeRepository>();
    }

    private void ArrangeStored(Episode? item)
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
        document["_etag"] = "v1";
        var response = _mocker.GetMock<ItemResponse<JsonElement>>();
        response.SetupGet(x => x.Resource).Returns(JsonSerializer.SerializeToElement(document, Written));
        read.ReturnsAsync(response.Object);
    }

    private Episode Episode() => _fixture.CreateStoredEpisode(_fixture.CreatePodcast());

    private AuditActor Person() => AuditActor.Person($"auth0|{_fixture.CreateYouTubeId()}");

    private static AuditRecord Earlier() => new()
    {
        At = DateTime.UtcNow.AddDays(-1),
        Actor = new AuditRecordActor { Kind = "system", Task = AuditTaskNames.IndexerEnrichment },
        Op = "update",
        Fields = [new AuditFieldChange { Field = "title", Changed = true }]
    };

    [Fact(DisplayName = "A changed field appends one record naming the person, the field, and its old and new values.")]
    public async Task change_is_recorded()
    {
        // Arrange
        var episode = Episode();
        ArrangeStored(episode);
        var before = episode.Title;
        var after = _fixture.CreateTitle(5);
        episode.Title = after;
        var actor = Person();

        // Act
        await Repository(true, actor).Save(episode);

        // Assert
        var record = _upserted!.AuditLog.Should().ContainSingle().Subject;
        record.Op.Should().Be("update");
        record.Actor.Kind.Should().Be("person");
        record.Actor.Subject.Should().Be(actor.Subject);
        var field = record.Fields.Should().ContainSingle().Subject;
        field.Field.Should().Be("title");
        JsonSerializer.Serialize(field.Before).Should().Be(JsonSerializer.Serialize(before));
        JsonSerializer.Serialize(field.After).Should().Be(JsonSerializer.Serialize(after));
    }

    [Fact(DisplayName = "An agent's write records its task, client and audit id as ref (#2200).")]
    public async Task agent_write_keeps_the_audit_id()
    {
        // Arrange
        var episode = Episode();
        ArrangeStored(episode);
        var client = _fixture.CreateYouTubeId();
        var auditId = _fixture.CreateGuid().ToString();
        episode.Title = _fixture.CreateShortTitle();

        // Act
        await Repository(true, AuditActor.System(AuditTaskNames.McpCuratorData, client, auditId)).Save(episode);

        // Assert
        var record = _upserted!.AuditLog!.Should().ContainSingle().Subject;
        record.Ref.Should().Be(auditId);
        record.Actor.Task.Should().Be(AuditTaskNames.McpCuratorData);
        record.Actor.ClientId.Should().Be(client);
    }

    [Fact(DisplayName = "With the writer off, which is the default, a change is written with no record.")]
    public async Task off_by_default()
    {
        // Arrange
        var episode = Episode();
        ArrangeStored(episode);
        episode.Title = _fixture.CreateTitle(5);

        // Act
        await Repository(new PlayableAuditOptions().Enabled, Person()).Save(episode);

        // Assert
        _upserted!.AuditLog.Should().BeNull();
    }

    [Theory(DisplayName = "The stored log is the source on update: a caller's stale or missing log never replaces it.")]
    [InlineData(true, 2)]
    [InlineData(false, 1)]
    public async Task stored_log_is_kept(bool enabled, int expected)
    {
        // Arrange
        var episode = Episode();
        episode.AuditLog = [Earlier()];
        ArrangeStored(episode);
        episode.AuditLog = null;
        episode.Title = _fixture.CreateTitle(5);

        // Act
        await Repository(enabled, Person()).Save(episode);

        // Assert
        _upserted!.AuditLog.Should().HaveCount(expected);
    }

    [Fact(DisplayName = "A save that differs only in its log writes nothing.")]
    public async Task log_alone_is_not_a_change()
    {
        // Arrange
        var episode = Episode();
        ArrangeStored(episode);
        episode.AuditLog = [Earlier()];

        // Act
        await Repository(true, Person()).Save(episode);

        // Assert
        _upserted.Should().BeNull();
    }

    [Fact(DisplayName = "A new item starts with no log, whatever its caller holds.")]
    public async Task create_has_no_log()
    {
        // Arrange
        var episode = Episode();
        episode.AuditLog = [Earlier()];
        ArrangeStored(null);

        // Act
        await Repository(true, Person()).Save(episode);

        // Assert
        _upserted!.AuditLog.Should().BeNull();
    }

    [Fact(DisplayName = "Restoring a backup into an empty place keeps its log and records the restore.")]
    public async Task restore_keeps_the_log()
    {
        // Arrange
        var episode = Episode();
        episode.AuditLog = [Earlier()];
        ArrangeStored(null);

        // Act
        await Repository(true, AuditActor.System(AuditTaskNames.CosmosDbUploader)).Restore(episode);

        // Assert
        _upserted!.AuditLog!.Select(x => x.Op).Should().Equal("update", "restored");
    }

    [Fact(DisplayName = "A change nobody claims is saved and recorded as system unattributed.")]
    public async Task unattributed_is_recorded()
    {
        // Arrange
        var episode = Episode();
        ArrangeStored(episode);
        episode.Title = _fixture.CreateTitle(5);

        // Act
        await Repository(true).Save(episode);

        // Assert
        var actor = _upserted!.AuditLog!.Single().Actor;
        actor.Kind.Should().Be("system");
        actor.Task.Should().Be("unattributed");
    }

    [Fact(DisplayName = "A description, and any value over 256 characters, is recorded by name only.")]
    public async Task long_values_are_names_only()
    {
        // Arrange
        var episode = Episode();
        ArrangeStored(episode);
        episode.Description = _fixture.CreateTitle(3);
        episode.Title = new string('a', 257);

        // Act
        await Repository(true, Person()).Save(episode);

        // Assert
        _upserted!.AuditLog!.Single().Fields.Should().HaveCount(2)
            .And.OnlyContain(x => x.Changed == true && x.Before == null && x.After == null);
    }

    [Fact(DisplayName = "A record stays within 1 KB: the fields that do not fit are counted, not kept.")]
    public async Task record_is_capped()
    {
        // Arrange
        var episode = Episode();
        episode.Title = new string('a', 250);
        ArrangeStored(episode);
        episode.Title = new string('b', 250);
        episode.SearchTerms = new string('c', 250);
        episode.Language = new string('d', 250);
        episode.Explicit = !episode.Explicit;

        // Act
        await Repository(true, Person()).Save(episode);

        // Assert
        var record = _upserted!.AuditLog!.Single();
        record.Truncated.Should().BeTrue();
        record.More.Should().BePositive();
        record.Fields.Count.Should().BeLessThan(4);
    }

    [Fact(DisplayName = "An item at 1.5 MB stops taking records and is still saved.")]
    public async Task full_item_still_saves()
    {
        // Arrange
        var episode = Episode();
        episode.Description = new string('a', PlayableWritePolicy.StopBytes);
        episode.AuditLog = [Earlier()];
        ArrangeStored(episode);
        episode.Title = _fixture.CreateTitle(5);

        // Act
        await Repository(true, Person()).Save(episode);

        // Assert
        _upserted!.AuditLog.Should().ContainSingle();
    }

    [Fact(DisplayName = "An item over 500 KB is warned about and still takes its record.")]
    public async Task large_item_warns()
    {
        // Arrange
        var episode = Episode();
        episode.Description = new string('a', PlayableWritePolicy.WarnBytes);
        ArrangeStored(episode);
        episode.Title = _fixture.CreateTitle(5);

        // Act
        await Repository(true, Person()).Save(episode);

        // Assert
        _upserted!.AuditLog.Should().ContainSingle();
        _mocker.GetMock<ILogger<PlayableWritePolicy>>().Invocations.Should().Contain(x =>
            x.Method.Name == nameof(ILogger.Log) && $"{x.Arguments[2]}".Contains("PlayableAudit.LogNearLimit"));
    }
}
