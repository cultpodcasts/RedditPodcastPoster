using System.Text.Json;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Persistence.Repositories;

namespace RedditPodcastPoster.Persistence.Tests;

/// <summary>
/// #1650: the organisation rename writes a news show's denormalised <c>newsOrganisationName</c> as one patch of its
/// own, never a full-document save, so the indexer's <c>lastIndexed</c> / <c>latestReleased</c> are left alone.
/// </summary>
public class NewsShowOrganisationNamePatchOperationsRules
{
    private readonly DomainTestFixture _fixture = new();

    [Fact(DisplayName =
        "Organisation rename patch: a news show's organisation name is set at /newsOrganisationName in a single " +
        "operation, because a patch touches only that member and so cannot overwrite the indexer-owned lastIndexed " +
        "and latestReleased the way a full-document save of a stale read would.")]
    public void organisation_name_is_set_alone()
    {
        // Arrange
        var name = _fixture.CreateTitle();

        // Act
        var operation = NewsShowOrganisationNamePatchOperations.Build(name);

        // Assert
        operation.OperationType.Should().Be(PatchOperationType.Set);
        operation.Path.Should().Be("/newsOrganisationName");
    }

    [Fact(DisplayName =
        "Organisation rename patch: the patched path is the wire name a news show document stores its organisation " +
        "name under, because a patch to any other path would leave the stored name stale.")]
    public void patched_path_is_the_news_show_wire_name()
    {
        // Arrange
        var show = new NewsShow(_fixture.CreateTitle()) { NewsOrganisationName = _fixture.CreateTitle() };

        // Act
        var json = JsonSerializer.SerializeToElement(show);

        // Assert
        json.TryGetProperty(NewsShowOrganisationNamePatchOperations.Member, out var stored).Should().BeTrue();
        stored.GetString().Should().Be(show.NewsOrganisationName);
        NewsShowOrganisationNamePatchOperations.Path.Should().Be("/" + NewsShowOrganisationNamePatchOperations.Member);
    }

    [Theory(DisplayName =
        "Organisation rename patch: a blank organisation name is refused, because the rename never writes an empty " +
        "outlet name onto a show.")]
    [InlineData("")]
    [InlineData("   ")]
    public void blank_name_is_refused(string name)
    {
        // Arrange
        // Act
        var build = () => NewsShowOrganisationNamePatchOperations.Build(name);

        // Assert
        build.Should().Throw<ArgumentException>();
    }
}
