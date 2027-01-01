using System.Text.Json;
using FluentAssertions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.Persistence.Tests.BusinessRules;

/// <summary>ADR 0008 S2: a news podcast is its own stored kind, a sibling of a podcast.</summary>
public class NewsPodcastModelRules
{
    private readonly DomainTestFixture _fixture = new();

    private NewsPodcast Create() => new()
    {
        Id = _fixture.CreateGuid(),
        Name = _fixture.CreateTitle(),
        NewsOrganisationId = _fixture.CreateGuid(),
        NewsOrganisationName = _fixture.CreateTitle(),
        IndexRemoved = true
    };

    [Fact(DisplayName =
        "A news podcast is stored with the NewsPodcast type and its owner under newsOrganisationId and newsOrganisationName, the names a news show uses.")]
    public void stored_news_podcast_names_its_kind_and_owner()
    {
        // Arrange
        var podcast = Create();

        // Act
        var stored = JsonSerializer.SerializeToElement(podcast);

        // Assert
        stored.GetProperty("type").GetString().Should().Be(nameof(ModelType.NewsPodcast));
        stored.GetProperty("newsOrganisationId").GetGuid().Should().Be(podcast.NewsOrganisationId);
        stored.GetProperty("newsOrganisationName").GetString().Should().Be(podcast.NewsOrganisationName);
    }

    [Fact(DisplayName =
        "A stored news podcast holds every member a stored podcast holds plus its owner, and no indexing block, so a transfer loses nothing.")]
    public void stored_news_podcast_keeps_every_podcast_member()
    {
        // Arrange
        var source = JsonSerializer.SerializeToElement(new Podcast { IndexRemoved = true })
            .EnumerateObject().Select(x => x.Name).ToList();

        // Act
        var stored = JsonSerializer.SerializeToElement(Create()).EnumerateObject().Select(x => x.Name).ToList();

        // Assert
        stored.Should().Contain(source);
        stored.Should().Contain(["newsOrganisationId", "newsOrganisationName"]);
        stored.Should().NotContain("indexing");
    }

    [Fact(DisplayName =
        "A news podcast is not a podcast, and it and a news show are the parents a news organisation owns.")]
    public void news_podcast_is_a_sibling_of_podcast_and_a_news_organisation_child()
    {
        // Arrange
        var type = typeof(NewsPodcast);

        // Act
        var children = new[] { type, typeof(NewsShow) };

        // Assert
        type.IsSealed.Should().BeTrue();
        type.BaseType.Should().Be(typeof(PodcastBase));
        children.Should().OnlyContain(x => typeof(INewsOrganisationChild).IsAssignableFrom(x));
    }
}
