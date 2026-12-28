using System.Text.Json;
using FluentAssertions;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.EntitySearchIndexer.Extensions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using Xunit;

namespace Indexer.Tests.BusinessRules;

/// <summary>#2024 (RPP #2102): the search document says that a news report's release is only a year.</summary>
public class YearOnlyNewsReportSearchRules
{
    private readonly DomainTestFixture _fixture = new();

    private NewsReport Report(CatalogueRelease release)
    {
        var organisation = new NewsOrganisation(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        var report = new NewsReport(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        report.SetNewsOrganisationProperties(organisation);
        report.Release = release;
        return report;
    }

    [Fact(DisplayName =
        "A year-only news report's Azure and D1 search documents say the release is only a year, so it is not " +
        "shown as 1 January.")]
    public void year_only_report_is_marked()
    {
        // Arrange
        var report = Report(CatalogueRelease.FromYear(DateTime.UtcNow.Year - 40));

        // Act
        var azure = CataloguePlayableSearchDocument.For(report);
        var d1 = D1SearchDocuments.For(report);

        // Assert
        azure.ReleaseYearOnly.Should().BeTrue();
        d1.ReleaseYearOnly.Should().BeTrue();
    }

    [Fact(DisplayName =
        "A year-only film's Azure and D1 search documents say the release is only a year, so it is not shown as " +
        "1 January (#2131).")]
    public void year_only_film_is_marked()
    {
        // Arrange
        var film = new Film(_fixture.CreateTitle()) { Release = CatalogueRelease.FromYear(DateTime.UtcNow.Year - 9) };

        // Act
        var azure = CataloguePlayableSearchDocument.For(film);
        var d1 = D1SearchDocuments.For(film);

        // Assert
        azure.ReleaseYearOnly.Should().BeTrue();
        d1.ReleaseYearOnly.Should().BeTrue();
    }

    [Fact(DisplayName =
        "A film with a full date sends no year-only mark at all, so it can be indexed before the index has the " +
        "field (#2131).")]
    public void dated_film_omits_the_mark()
    {
        // Arrange
        var film = new Film(_fixture.CreateTitle())
        {
            Release = CatalogueRelease.FromDate(DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30)))
        };

        // Act
        var azure = CataloguePlayableSearchDocument.For(film);
        var d1 = D1SearchDocuments.For(film);

        // Assert
        JsonSerializer.Serialize(azure).Should().NotContainEquivalentOf("releaseYearOnly");
        JsonSerializer.Serialize(d1).Should().NotContainEquivalentOf("releaseYearOnly");
    }

    [Fact(DisplayName =
        "A news report with a full date sends no year-only mark at all, so it can be indexed before the index has " +
        "the field.")]
    public void dated_report_omits_the_mark()
    {
        // Arrange
        var report = Report(CatalogueRelease.FromDateTimeUtc(DateTime.UtcNow.AddDays(-30)));

        // Act
        var azure = CataloguePlayableSearchDocument.For(report);
        var d1 = D1SearchDocuments.For(report);

        // Assert
        azure.ReleaseYearOnly.Should().BeNull();
        d1.ReleaseYearOnly.Should().BeNull();
        JsonSerializer.Serialize(azure).Should().NotContainEquivalentOf("releaseYearOnly");
        JsonSerializer.Serialize(d1).Should().NotContainEquivalentOf("releaseYearOnly");
    }
}
