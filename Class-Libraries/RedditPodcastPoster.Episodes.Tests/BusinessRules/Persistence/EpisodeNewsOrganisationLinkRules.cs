using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using Xunit;

namespace RedditPodcastPoster.Episodes.Tests.BusinessRules.Persistence;

public class EpisodeNewsOrganisationLinkRules
{
    private readonly DomainTestFixture _fixture = new();

    [Fact(DisplayName =
        "An episode with a news organisation id and name, or with neither, is valid, because the two members travel " +
        "together (ADR 0008).")]
    public void both_or_neither_is_valid()
    {
        // Arrange
        var standalone = _fixture.CreateEpisode();
        var owned = _fixture.CreateEpisode(e =>
        {
            e.NewsOrganisationId = _fixture.CreateGuid();
            e.NewsOrganisationName = _fixture.CreateTitle();
        });

        // Act
        var validate = () =>
        {
            EpisodeParentLink.Validate(standalone);
            EpisodeParentLink.Validate(owned);
        };

        // Assert
        validate.Should().NotThrow();
    }

    [Theory(DisplayName =
        "An episode with only one of news organisation id and name, or with an empty id or blank name, is refused, " +
        "because a half link would leave readers unable to tell which parent owns the episode (ADR 0008).")]
    [InlineData(true, false, null)]
    [InlineData(false, false, "name")]
    [InlineData(true, false, " ")]
    [InlineData(true, false, "")]
    [InlineData(false, true, "name")]
    [InlineData(false, true, null)]
    public void half_a_link_is_refused(bool realId, bool emptyId, string? name)
    {
        // Arrange
        var episode = _fixture.CreateEpisode(e =>
        {
            e.NewsOrganisationId = realId ? _fixture.CreateGuid() : emptyId ? Guid.Empty : null;
            e.NewsOrganisationName = name;
        });

        // Act
        var validate = () => EpisodeParentLink.Validate(episode);

        // Assert
        validate.Should().Throw<InvalidOperationException>();
    }

    [Fact(DisplayName =
        "SetPodcastProperties refuses an episode with half a news organisation link and changes nothing, because the " +
        "half link must not be carried into a save (ADR 0008).")]
    public void set_podcast_properties_refuses_half_a_link()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var originalPodcastId = _fixture.CreateGuid();
        var episode = _fixture.CreateEpisode(e =>
        {
            e.PodcastId = originalPodcastId;
            e.NewsOrganisationId = _fixture.CreateGuid();
        });

        // Act
        var set = () => episode.SetPodcastProperties(podcast);

        // Assert
        set.Should().Throw<InvalidOperationException>();
        episode.PodcastId.Should().Be(originalPodcastId);
    }

    [Fact(DisplayName =
        "A stored episode with no news organisation has neither member in its document, because existing documents " +
        "must not change shape (ADR 0008).")]
    public void null_members_are_not_stored()
    {
        // Arrange
        var episode = _fixture.CreateEpisode();

        // Act
        var stored = JsonSerializer.SerializeToNode(episode)!.AsObject();

        // Assert
        stored.ContainsKey("newsOrganisationId").Should().BeFalse();
        stored.ContainsKey("newsOrganisationName").Should().BeFalse();
    }

    [Fact(DisplayName =
        "A stored episode keeps its news organisation id and name as newsOrganisationId and newsOrganisationName, " +
        "because news reports and news shows already use those names (ADR 0008).")]
    public void members_are_stored_and_read_back()
    {
        // Arrange
        var organisationId = _fixture.CreateGuid();
        var organisationName = _fixture.CreateTitle();
        var episode = _fixture.CreateEpisode(e =>
        {
            e.NewsOrganisationId = organisationId;
            e.NewsOrganisationName = organisationName;
        });

        // Act
        var stored = JsonSerializer.SerializeToNode(episode)!.AsObject();
        var read = stored.Deserialize<Episode>()!;

        // Assert
        stored["newsOrganisationId"]!.GetValue<Guid>().Should().Be(organisationId);
        stored["newsOrganisationName"]!.GetValue<string>().Should().Be(organisationName);
        read.NewsOrganisationId.Should().Be(organisationId);
        read.NewsOrganisationName.Should().Be(organisationName);
    }

    [Fact(DisplayName =
        "The in-memory episode repository returns a saved episode with its news organisation id and name, because " +
        "rules that use it must see the same parent link a real repository would store (ADR 0008).")]
    public async Task in_memory_repository_keeps_the_link()
    {
        // Arrange
        var organisationId = _fixture.CreateGuid();
        var organisationName = _fixture.CreateTitle();
        var episode = _fixture.CreateEpisode(e =>
        {
            e.NewsOrganisationId = organisationId;
            e.NewsOrganisationName = organisationName;
        });
        var sut = new InMemoryEpisodeRepository();

        // Act
        await sut.Save(episode);
        var stored = sut.GetStored(episode.Id);

        // Assert
        stored.NewsOrganisationId.Should().Be(organisationId);
        stored.NewsOrganisationName.Should().Be(organisationName);
    }
}
