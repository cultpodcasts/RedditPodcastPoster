using System.Text.Json;
using Api.Dtos;
using Api.Dtos.Extensions;
using AutoFixture;
using FluentAssertions;
using RedditPodcastPoster.Models.Podcasts;
using Xunit;

namespace FunctionHost.Tests.BusinessRules;

public class YouTubeIndexingHintsWireRules
{
    private readonly Fixture _fixture = new();

    private sealed class Dto : ServiceIdsDto;

    [Fact(DisplayName =
        "Every stored YouTube indexing hint and playlist history member reaches the api with the same name and value, " +
        "because the DTO copies them one by one and a new member would be dropped silently (#1961).")]
    public void stored_hints_reach_the_wire_whole()
    {
        // Arrange
        var hints = _fixture.Create<YouTubeIndexingHints>();
        var history = _fixture.CreateMany<YouTubePlaylistIdHistoryEntry>().ToList();
        var indexing = new RedditPodcastPoster.Models.Catalogue.CatalogueIndexingSource
        {
            YouTubePlaylistId = hints.PlaylistId!,
            YouTubeIndexingHints = hints,
            YouTubePlaylistIdHistory = history
        };

        // Act
        var dto = new Dto().WithServiceIds(indexing);

        // Assert
        JsonSerializer.Serialize(dto.YouTubeIndexingHints).Should().Be(JsonSerializer.Serialize(hints));
        JsonSerializer.Serialize(dto.YouTubePlaylistIdHistory).Should().Be(JsonSerializer.Serialize(history));
    }
}
