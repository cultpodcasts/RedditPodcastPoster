using System.Reflection;
using System.Text.Json;
using CultPodcasts.DatabasePublisher.Mapping;
using CultPodcasts.DatabasePublisher.PublicModels;
using FluentAssertions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.TvShows;

namespace CultPodcasts.DatabasePublisher.Tests.BusinessRules;

/// <summary>The public database never holds a playable's <c>auditLog</c> (#1937 slice 3).</summary>
public class AuditLogNotPublishedRules
{
    private readonly DomainTestFixture _fixture = new();

    private List<AuditRecord> History(string marker) =>
    [
        new()
        {
            At = DomainTestFixture.UtcAtTime(-1, _fixture.CreateNonMidnightTimeOfDay()),
            Actor = new AuditRecordActor {Kind = "person", Subject = marker},
            Op = "update"
        }
    ];

    [Fact(DisplayName = "A public file built from playables with a history holds none of it.")]
    public void public_files_hold_no_history()
    {
        // Arrange
        var marker = _fixture.CreateGuid().ToString("N");
        var tvEpisode = new TvShowEpisode {Title = _fixture.CreateTitle(), AuditLog = History(marker)};
        var report = new NewsReport {Title = _fixture.CreateTitle(), AuditLog = History(marker)};
        var film = new Film(_fixture.CreateTitle()) {AuditLog = History(marker)};

        // Act
        object[] files =
        [
            PublicCatalogueMapper.ToPublic(new TvShow {Name = _fixture.CreateTitle()}, [tvEpisode]),
            PublicCatalogueMapper.ToPublic(new NewsOrganisation {Name = _fixture.CreateTitle()}, [report]),
            PublicCatalogueMapper.ToPublic(new NewsShow {Name = _fixture.CreateTitle()}, [report]),
            PublicCatalogueMapper.ToPublic(film)
        ];
        var json = string.Concat(files.Select(x => JsonSerializer.Serialize(x, x.GetType())));

        // Assert
        json.Should().Contain(tvEpisode.Title).And.Contain(report.Title)
            .And.NotContain(marker).And.NotContain("auditLog");
    }

    [Fact(DisplayName = "No public file type has an auditLog, the podcast file included.")]
    public void no_public_type_has_an_auditlog()
    {
        // Arrange
        var publicTypes = typeof(PublicEpisode).Assembly.GetTypes()
            .Where(x => x.Namespace == typeof(PublicEpisode).Namespace)
            .ToArray();

        // Act
        var properties = publicTypes
            .SelectMany(x => x.GetProperties(BindingFlags.Instance | BindingFlags.Public))
            .Select(x => x.Name)
            .ToArray();

        // Assert
        publicTypes.Should().Contain(typeof(PublicEpisode));
        properties.Should().NotContain(x => x.Equals("AuditLog", StringComparison.OrdinalIgnoreCase));
    }
}
