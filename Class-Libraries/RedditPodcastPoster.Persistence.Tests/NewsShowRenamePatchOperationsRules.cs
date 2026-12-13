using System.Text.Json;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Persistence.Repositories;

namespace RedditPodcastPoster.Persistence.Tests;

/// <summary>
/// #1414: the news show rename writes the show's <c>name</c> and <c>fileKey</c> as one patch, never a full-document
/// save, so the indexer's <c>lastIndexed</c> / <c>latestReleased</c> / <c>indexing</c> are left alone.
/// </summary>
public class NewsShowRenamePatchOperationsRules
{
    private readonly DomainTestFixture _fixture = new();

    [Fact(DisplayName =
        "News show rename patch: only /name and /fileKey are set, as Set operations, because a patch touches only those members " +
        "and so cannot overwrite the indexer-owned lastIndexed, latestReleased and indexing the way a full save of a stale read would.")]
    public void only_name_and_file_key_are_set()
    {
        // Arrange
        var name = _fixture.CreateTitle();

        // Act
        var operations = NewsShowRenamePatchOperations.Build(name, "newsshow-synthetic");

        // Assert
        operations.Select(o => o.OperationType).Should().OnlyContain(t => t == PatchOperationType.Set);
        operations.Select(o => o.Path).Should().Equal("/name", "/fileKey");
    }

    [Fact(DisplayName =
        "News show rename patch: the patched paths are the wire names a news show document stores its name and file key under, " +
        "because a patch to any other path would leave the stored name stale.")]
    public void patched_paths_are_the_news_show_wire_names()
    {
        // Arrange
        var show = new NewsShow(_fixture.CreateTitle());

        // Act
        var json = JsonSerializer.SerializeToElement(show);

        // Assert
        json.TryGetProperty(NewsShowRenamePatchOperations.NamePath.TrimStart('/'), out var name).Should().BeTrue();
        name.GetString().Should().Be(show.Name);
        json.TryGetProperty(NewsShowRenamePatchOperations.FileKeyPath.TrimStart('/'), out var fileKey).Should().BeTrue();
        fileKey.GetString().Should().Be(show.FileKey);
    }

    [Theory(DisplayName =
        "News show rename patch: a blank name or file key is refused, because the rename never writes an empty name or key onto a show.")]
    [InlineData("", "newsshow-x")]
    [InlineData("   ", "newsshow-x")]
    [InlineData("Synthetic", "")]
    public void blank_values_are_refused(string name, string fileKey)
    {
        // Arrange
        // Act
        var build = () => NewsShowRenamePatchOperations.Build(name, fileKey);

        // Assert
        build.Should().Throw<ArgumentException>();
    }
}
