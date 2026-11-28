using Api.Dtos.Extensions;
using Api.Models;
using Api.Services.Podcasts;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using Xunit;
using DtoPodcastChangeRequest = Api.Dtos.PodcastChangeRequest;

namespace FunctionHost.Tests.Api.Services.Podcasts;

/// <summary>#1606: curator PATCH round-trip for the unlisted / internal-only series flag.</summary>
public class PodcastChangeApplierUnlistedRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly PodcastChangeApplier _applier = new(NullLogger<PodcastChangeApplier>.Instance);

    [Fact(DisplayName =
        "Plain English rule: when a podcast change request sets unlisted true, then the applier stores Unlisted true and GET maps it, " +
        "because curators mark a series internal-only without removing it from Cosmos (#1606).")]
    public void applies_unlisted_true_and_dto_round_trips()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        podcast.Unlisted = null;
        var request = new PodcastChangeRequest { Unlisted = true };

        // Act
        _applier.Apply(podcast, request);
        var dto = podcast.ToDto();

        // Assert
        podcast.IsUnlisted().Should().BeTrue();
        dto.Unlisted.Should().BeTrue();
    }

    [Fact(DisplayName =
        "Plain English rule: when a podcast change request sets unlisted false, then the applier clears Unlisted to null, " +
        "because false/empty clears the flag so Cosmos omits the property (#1606).")]
    public void applies_unlisted_false_clears_to_null()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p => p.Unlisted = true);
        var request = new PodcastChangeRequest { Unlisted = false };

        // Act
        _applier.Apply(podcast, request);

        // Assert
        podcast.Unlisted.Should().BeNull();
        podcast.IsUnlisted().Should().BeFalse();
        podcast.ToDto().Unlisted.Should().BeNull();
    }

    [Fact(DisplayName =
        "Plain English rule: when a DTO PodcastChangeRequest carries unlisted, then ToModel copies it onto the API model, " +
        "because the HTTP wire must round-trip the curator flag (#1606).")]
    public void dto_to_model_copies_unlisted()
    {
        // Arrange
        var dto = new DtoPodcastChangeRequest { Unlisted = true };

        // Act
        var model = dto.ToModel();

        // Assert
        model.Unlisted.Should().BeTrue();
    }
}
