using Api.Dtos.Extensions;
using Api.Models;
using Api.Services.Podcasts;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using Xunit;
using DtoPodcastChangeRequest = Api.Dtos.PodcastChangeRequest;

namespace FunctionHost.Tests.Api.Services.Podcasts;

/// <summary>#1606: curator PATCH round-trip for IndexRemoved (hourly Index of a removed parent).</summary>
public class PodcastChangeApplierIndexRemovedRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly PodcastChangeApplier _applier = new(NullLogger<PodcastChangeApplier>.Instance);

    [Fact(DisplayName =
        "Plain English rule: when a podcast change request sets indexRemoved true, then the applier stores IndexRemoved true and GET maps it, " +
        "because curators keep hourly Index on a removed parent so Cosmos stays fresh (#1606).")]
    public void applies_index_removed_true_and_dto_round_trips()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        podcast.IndexRemoved = null;
        var request = new PodcastChangeRequest { IndexRemoved = true };

        // Act
        _applier.Apply(podcast, request);
        var dto = podcast.ToDto();

        // Assert
        podcast.IsIndexRemoved().Should().BeTrue();
        dto.IndexRemoved.Should().BeTrue();
    }

    [Fact(DisplayName =
        "Plain English rule: when a podcast change request sets indexRemoved false, then the applier clears IndexRemoved to null, " +
        "because false clears the flag so Cosmos omits the property (#1606).")]
    public void applies_index_removed_false_clears_to_null()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p => p.IndexRemoved = true);
        var request = new PodcastChangeRequest { IndexRemoved = false };

        // Act
        _applier.Apply(podcast, request);

        // Assert
        podcast.IndexRemoved.Should().BeNull();
        podcast.IsIndexRemoved().Should().BeFalse();
        podcast.ToDto().IndexRemoved.Should().BeNull();
    }

    [Fact(DisplayName =
        "Plain English rule: when a DTO PodcastChangeRequest carries indexRemoved, then ToModel copies it onto the API model, " +
        "because the HTTP wire must round-trip the curator flag (#1606).")]
    public void dto_to_model_copies_index_removed()
    {
        // Arrange
        var dto = new DtoPodcastChangeRequest { IndexRemoved = true };

        // Act
        var model = dto.ToModel();

        // Assert
        model.IndexRemoved.Should().BeTrue();
    }
}
