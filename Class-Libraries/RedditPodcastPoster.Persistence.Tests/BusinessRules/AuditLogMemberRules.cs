using System.Text.Json;
using FluentAssertions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Providers;
using Xunit;

namespace RedditPodcastPoster.Persistence.Tests.BusinessRules;

/// <summary>The stored shape of <c>auditLog</c> (#1937 slice 3), with the serializer the repositories use.</summary>
public class AuditLogMemberRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly JsonSerializerOptions _options = new JsonSerializerOptionsProvider().GetJsonSerializerOptions();

    public static TheoryData<Type> PlayableKinds =>
        [typeof(Episode), typeof(TvShowEpisode), typeof(NewsReport), typeof(Film)];

    [Theory(DisplayName = "A playable with no history is stored without an auditLog property, as before.")]
    [MemberData(nameof(PlayableKinds))]
    public void no_history_no_property(Type kind)
    {
        // Arrange
        var playable = (IPlayable)Activator.CreateInstance(kind)!;

        // Act
        var json = JsonSerializer.Serialize(playable, kind, _options);

        // Assert
        playable.AuditLog.Should().BeNull();
        json.Should().NotContain("auditLog");
    }

    [Theory(DisplayName =
        "A stored history survives a read and a write, so a save, a backup and a restore do not lose it.")]
    [MemberData(nameof(PlayableKinds))]
    public void history_round_trips(Type kind)
    {
        // Arrange
        var playable = (IPlayable)Activator.CreateInstance(kind)!;
        var record = new AuditRecord
        {
            At = DomainTestFixture.UtcAtTime(-3, _fixture.CreateNonMidnightTimeOfDay()),
            Actor = new AuditRecordActor {Kind = "person", Subject = _fixture.CreateTitle()},
            Op = "update",
            Fields =
            [
                new AuditFieldChange
                {
                    Field = "title",
                    Before = JsonSerializer.SerializeToElement(_fixture.CreateTitle()),
                    After = JsonSerializer.SerializeToElement(_fixture.CreateTitle())
                },
                new AuditFieldChange {Field = "description", Changed = true}
            ]
        };
        playable.AuditLog = [record];

        // Act
        var json = JsonSerializer.Serialize(playable, kind, _options);
        var read = (IPlayable)JsonSerializer.Deserialize(json, kind, _options)!;

        // Assert
        json.Should().Contain("\"auditLog\"");
        JsonSerializer.Serialize(read, kind, _options).Should().Be(json);
        read.AuditLog.Should().ContainSingle().Which.Fields.Should().HaveCount(2);
    }
}
