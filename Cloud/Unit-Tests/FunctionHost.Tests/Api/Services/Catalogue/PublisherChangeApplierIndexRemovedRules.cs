using Api.Dtos;
using Api.Dtos.Extensions;
using Api.Services.Catalogue;
using FluentAssertions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.TvShows;
using Xunit;
using DtoTvShowChangeRequest = global::Api.Dtos.TvShowChangeRequest;
using ModelTvShowChangeRequest = global::Api.Models.TvShowChangeRequest;

namespace FunctionHost.Tests.Api.Services.Catalogue;

/// <summary>#1606: curator PATCH round-trip for publisher IndexRemoved (TV/News/Film wire).</summary>
public class PublisherChangeApplierIndexRemovedRules
{
    private readonly DomainTestFixture _fixture = new();

    [Fact(DisplayName =
        "Plain English rule: when a publisher fields change sets indexRemoved true, then the applier stores IndexRemoved true and GET maps it, " +
        "because curators keep hourly Index on a removed TV/news/film parent so Cosmos stays fresh (#1606).")]
    public void applies_index_removed_true_and_dto_round_trips()
    {
        // Arrange
        var show = new TvShow(_fixture.CreateTitle()) { IndexRemoved = null };
        var change = new ModelTvShowChangeRequest { IndexRemoved = true };

        // Act
        PublisherChangeApplier.Apply(show, change);
        var dto = new TvShowDto().WithPublisherFields(show);

        // Assert
        show.IsIndexRemoved().Should().BeTrue();
        dto.IndexRemoved.Should().BeTrue();
    }

    [Fact(DisplayName =
        "Plain English rule: when a publisher fields change sets indexRemoved false, then the applier clears IndexRemoved to null, " +
        "because false clears the flag so Cosmos omits the property (#1606).")]
    public void applies_index_removed_false_clears_to_null()
    {
        // Arrange
        var show = new TvShow(_fixture.CreateTitle()) { IndexRemoved = true };
        var change = new ModelTvShowChangeRequest { IndexRemoved = false };

        // Act
        PublisherChangeApplier.Apply(show, change);
        var dto = new TvShowDto().WithPublisherFields(show);

        // Assert
        show.IndexRemoved.Should().BeNull();
        show.IsIndexRemoved().Should().BeFalse();
        dto.IndexRemoved.Should().BeNull();
    }

    [Fact(DisplayName =
        "Plain English rule: when a DTO TvShowChangeRequest carries indexRemoved, then ToModel copies it onto the API model, " +
        "because the HTTP wire must round-trip the curator publisher flag (#1606).")]
    public void dto_to_model_copies_index_removed()
    {
        // Arrange
        var dto = new DtoTvShowChangeRequest { IndexRemoved = true };

        // Act
        var model = dto.ToModel();

        // Assert
        model.IndexRemoved.Should().BeTrue();
    }
}
