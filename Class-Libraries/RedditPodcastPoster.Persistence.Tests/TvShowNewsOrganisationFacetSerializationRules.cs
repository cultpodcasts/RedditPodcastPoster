using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Providers;

namespace RedditPodcastPoster.Persistence.Tests;

/// <summary>
/// The belongs-to-news-org facet on a TV show (#1414 / #1658): optional, so stored shows without one are unchanged.
/// </summary>
public class TvShowNewsOrganisationFacetSerializationRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly JsonSerializerOptions _options = new JsonSerializerOptionsProvider().GetJsonSerializerOptions();

    [Fact(DisplayName =
        "When a TV show belongs to a news organisation, the id is written as newsOrganisationId and round-trips, " +
        "so a hub can find the show by that facet.")]
    public void facet_writes_as_news_organisation_id_and_round_trips()
    {
        // Arrange
        var organisationId = _fixture.CreateGuid();
        var show = new TvShow("Dateline") { NewsOrganisationId = organisationId };

        // Act
        var json = JsonSerializer.SerializeToNode(show, _options)!.AsObject();
        var read = json.Deserialize<TvShow>(_options)!;

        // Assert
        json["newsOrganisationId"]!.GetValue<Guid>().Should().Be(organisationId);
        read.NewsOrganisationId.Should().Be(organisationId);
    }

    [Fact(DisplayName =
        "When a TV show has no news organisation, newsOrganisationId is omitted from the document, because a show " +
        "without the facet must serialise exactly as before.")]
    public void facet_is_omitted_when_unset()
    {
        // Arrange
        var show = new TvShow("Some Programme");

        // Act
        var json = JsonSerializer.SerializeToNode(show, _options)!.AsObject();

        // Assert
        json.ContainsKey("newsOrganisationId").Should().BeFalse();
    }

    [Fact(DisplayName =
        "When a stored TV show document has no newsOrganisationId, it reads with the facet unset, because existing " +
        "shows predate the facet.")]
    public void document_without_the_facet_reads_as_unset()
    {
        // Arrange
        var json = JsonSerializer.SerializeToNode(new TvShow("Older Show"), _options)!.AsObject();
        json.Remove("newsOrganisationId");

        // Act
        var read = json.Deserialize<TvShow>(_options)!;

        // Assert
        read.NewsOrganisationId.Should().BeNull();
    }
}
