using Api.Dtos.Extensions;
using Api.Models;
using Api.Services.Podcasts;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Podcasts;
using System.Text.Json;
using Xunit;

namespace FunctionHost.Tests.Api.Services.Podcasts;

/// <summary>#1872: the curator flag "podcast carries films" (<c>carriesFilms</c>), default off.</summary>
public class PodcastChangeApplierCarriesFilmsRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly PodcastChangeApplier _applier = new(NullLogger<PodcastChangeApplier>.Instance);

    [Fact(DisplayName =
        "Podcast PATCH carriesFilms true sets the flag, because the curator opts a podcast in to film suggestions on discovery results (#1872).")]
    public void patch_sets_carries_films()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var request = new PodcastChangeRequest { CarriesFilms = true };

        // Act
        _applier.Apply(podcast, request);

        // Assert
        podcast.CarriesFilms.Should().BeTrue();
    }

    [Fact(DisplayName =
        "Podcast PATCH carriesFilms false clears the flag back to off (null), because the default is off and a stored false adds nothing.")]
    public void patch_clears_carries_films()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        podcast.CarriesFilms = true;
        var request = new PodcastChangeRequest { CarriesFilms = false };

        // Act
        _applier.Apply(podcast, request);

        // Assert
        podcast.CarriesFilms.Should().BeNull();
    }

    [Fact(DisplayName =
        "Podcast PATCH declinedFilmIds replaces the list, an empty list clears it and an omitted field keeps it, so the curator can undo Keep as podcast (#1938).")]
    public void patch_replaces_clears_and_keeps_declined_films()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        podcast.DeclinedFilmIds = [first, second];

        // Act
        _applier.Apply(podcast, new PodcastChangeRequest { SearchTerms = "synthetic" });
        var kept = podcast.DeclinedFilmIds?.ToArray();
        _applier.Apply(podcast, new PodcastChangeRequest { DeclinedFilmIds = [second] });
        var replaced = podcast.DeclinedFilmIds?.ToArray();
        _applier.Apply(podcast, new PodcastChangeRequest { DeclinedFilmIds = [] });

        // Assert
        kept.Should().Equal(first, second);
        replaced.Should().Equal(second);
        podcast.DeclinedFilmIds.Should().BeNull();
    }

    [Fact(DisplayName =
        "Podcast PATCH without carriesFilms leaves the flag unchanged, because an omitted field is not a change.")]
    public void patch_without_carries_films_keeps_the_flag()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        podcast.CarriesFilms = true;

        // Act
        _applier.Apply(podcast, new PodcastChangeRequest { SearchTerms = "synthetic" });

        // Assert
        podcast.CarriesFilms.Should().BeTrue();
    }

    [Fact(DisplayName =
        "PATCH carriesFilms wire name reaches the podcast model via ToModel so a rename or missed copy fails tests.")]
    public void carries_films_wire_name()
    {
        // Arrange
        const string json = """{"carriesFilms":true}""";

        // Act
        var change = JsonSerializer.Deserialize<global::Api.Dtos.PodcastChangeRequest>(json)!.ToModel();

        // Assert
        change.CarriesFilms.Should().BeTrue();
    }

    [Fact(DisplayName =
        "The podcast read model reports carriesFilms while it is true and omits it while it is off, because the client GETs the podcast after the PATCH acknowledgement and binds that body (CQRS).")]
    public void read_model_round_trips_the_flag()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        podcast.CarriesFilms = true;

        // Act
        var dto = podcast.ToDto();
        var json = JsonSerializer.Serialize(dto);

        // Assert
        dto.CarriesFilms.Should().BeTrue();
        json.Should().Contain("\"carriesFilms\":true");
        podcast.CarriesFilms = null;
        JsonSerializer.Serialize(podcast.ToDto()).Should().NotContain("carriesFilms");
    }

    [Fact(DisplayName =
        "The stored podcast document round-trips carriesFilms under that name and omits it while off, because Cosmos holds the flag on the podcast document and the default is off.")]
    public void stored_document_round_trips_the_flag()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        podcast.CarriesFilms = true;

        // Act
        var json = JsonSerializer.Serialize(podcast);
        var read = JsonSerializer.Deserialize<Podcast>(json)!;
        podcast.CarriesFilms = null;
        var off = JsonSerializer.Serialize(podcast);

        // Assert
        json.Should().Contain("\"carriesFilms\":true");
        read.CarriesFilms.Should().BeTrue();
        off.Should().NotContain("carriesFilms");
    }
}
