using Api.Dtos.Extensions;
using Api.Models;
using AutoFixture;
using FluentAssertions;
using RedditPodcastPoster.Models.Discovery;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.Discovery;

public class DiscoveryDescriptionRegexDisplayRules
{
    private const string TrimRegex = @"^(?<body>.*?)\s*About Me.*$";
    private readonly Fixture _fixture = new();

    private (DiscoveryResult Item, Guid PodcastId) CreateItem(string description)
    {
        var podcastId = _fixture.Create<Guid>();
        return (new DiscoveryResult
        {
            EpisodeName = _fixture.Create<string>(),
            Description = description,
            MatchingPodcastIds = [podcastId]
        }, podcastId);
    }

    private static Dictionary<Guid, DiscoveryPodcastInfo> Info(Guid id, string? regex) =>
        new() { [id] = new DiscoveryPodcastInfo("Podcast", true, 1, DescriptionRegex: regex) };

    private static string? Shown(DiscoveryResult item, Dictionary<Guid, DiscoveryPodcastInfo> info) =>
        item.ToDiscoveryResponseItem(new Dictionary<Guid, global::Api.Dtos.DiscoveryResponse.Item.MatchingPodcast>(),
                info)
            .Description;

    [Fact(DisplayName =
        "When a matched podcast has a DescriptionRegex that matches, the discovery result card shows the body group instead of the full description.")]
    public void matching_regex_trims_displayed_description()
    {
        // Arrange
        var useful = _fixture.Create<string>();
        var (item, id) = CreateItem($"{useful} About Me {_fixture.Create<string>()} patreon");

        // Act
        var shown = Shown(item, Info(id, TrimRegex));

        // Assert
        shown.Should().Be(useful);
    }

    [Fact(DisplayName =
        "When the matched podcast has no DescriptionRegex, the discovery result card shows the full description.")]
    public void no_regex_shows_full_description()
    {
        // Arrange
        var (item, id) = CreateItem($"{_fixture.Create<string>()} About Me {_fixture.Create<string>()}");

        // Act
        var shown = Shown(item, Info(id, null));

        // Assert
        shown.Should().Be(item.Description);
    }

    [Fact(DisplayName =
        "When the DescriptionRegex does not match the description, the discovery result card shows the full description.")]
    public void non_matching_regex_shows_full_description()
    {
        // Arrange
        var (item, id) = CreateItem(_fixture.Create<string>());

        // Act
        var shown = Shown(item, Info(id, @"^ZZZ(?<body>.*)$"));

        // Assert
        shown.Should().Be(item.Description);
    }

    [Fact(DisplayName =
        "When the DescriptionRegex times out (catastrophic backtracking), the discovery result card shows the full description and does not throw.")]
    public void timing_out_regex_shows_full_description()
    {
        // Arrange
        var (item, id) = CreateItem(new string('a', 60) + "!");

        // Act
        var shown = Shown(item, Info(id, @"^(?<body>(a+)+)$"));

        // Assert
        shown.Should().Be(item.Description);
    }

    [Fact(DisplayName =
        "A DescriptionRegex containing the {episode-title} token is expanded per result before it is applied to the displayed description.")]
    public void regex_tokens_are_expanded_per_result()
    {
        // Arrange
        var title = _fixture.Create<string>();
        var body = _fixture.Create<string>();
        var (item, id) = CreateItem($"{title} - {body}");
        item.EpisodeName = title;

        // Act
        var shown = Shown(item, Info(id, @"^\s*{episode-title}\s*[-]\s*(?<body>.*)$"));

        // Assert
        shown.Should().Be(body);
    }

    [Fact(DisplayName =
        "Applying the DescriptionRegex for display never changes the stored discovery result description (a query changes nothing).")]
    public void display_does_not_mutate_the_stored_result()
    {
        // Arrange
        var (item, id) = CreateItem($"{_fixture.Create<string>()} About Me {_fixture.Create<string>()}");
        var stored = item.Description;

        // Act
        _ = Shown(item, Info(id, TrimRegex));

        // Assert
        item.Description.Should().Be(stored);
    }
}
