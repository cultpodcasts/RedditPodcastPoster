using System.Text.Json;
using FluentAssertions;
using RedditPodcastPoster.EntitySearchIndexer.Extensions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Search.Models;
using Xunit;

namespace Indexer.Tests.BusinessRules;

/// <summary>#1616 slice 4 (RPP #1647): push-path Azure search document show fields for news.</summary>
public class CataloguePlayableSearchDocumentNewsShowRules
{
    private readonly DomainTestFixture _fixture = new();

    [Fact(DisplayName =
        "A show report's search document carries newsShowId and newsShowName while seriesName stays the organisation, " +
        "because the show hub filters on newsShowId and the organisation hub must keep finding every brand (#1616).")]
    public void show_report_document_carries_show_id_and_name()
    {
        // Arrange
        var organisation = new NewsOrganisation(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        var show = new NewsShow($"  {_fixture.CreateTitle()}  ") { Id = _fixture.CreateGuid() };
        var report = new NewsReport(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        report.SetNewsOrganisationProperties(organisation);
        report.SetNewsShowProperties(show);

        // Act
        var record = CataloguePlayableSearchDocument.For(report);

        // Assert
        record.ContentKind.Should().Be(SearchContentKind.NewsReport);
        record.SeriesName.Should().Be(organisation.Name.Trim());
        record.NewsShowId.Should().Be(show.Id.ToString());
        record.NewsShowName.Should().Be(show.Name.Trim());
    }

    [Fact(DisplayName =
        "A desk report's search document carries neither newsShowId nor newsShowName and they are omitted from the " +
        "JSON, so only a real show puts a report on a show hub and merges never clear another kind's field.")]
    public void desk_report_document_omits_show_fields()
    {
        // Arrange
        var organisation = new NewsOrganisation(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        var report = new NewsReport(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        report.SetNewsOrganisationProperties(organisation);

        // Act
        var record = CataloguePlayableSearchDocument.For(report);

        // Assert
        record.NewsShowId.Should().BeNull();
        record.NewsShowName.Should().BeNull();
        var json = JsonSerializer.Serialize(record);
        json.Should().NotContain("newsShowId");
        json.Should().NotContain("newsShowName");
    }
}
