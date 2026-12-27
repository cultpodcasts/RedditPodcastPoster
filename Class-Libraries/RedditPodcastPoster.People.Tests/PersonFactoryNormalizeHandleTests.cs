using FluentAssertions;
using RedditPodcastPoster.Models.Social;
using RedditPodcastPoster.People.Factories;

namespace RedditPodcastPoster.People.Tests;

public class PersonFactoryNormalizeHandleTests
{
    [Theory(DisplayName = "A blank person handle normalises to null")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NormalizeHandle_Blank_ReturnsNull(string? input)
    {
        // Arrange

        // Act
        var result = PersonFactory.NormalizeHandle(input, SocialNetwork.Twitter);

        // Assert
        result.Should().BeNull();
    }

    [Theory(DisplayName = "A single person handle gains exactly one leading @")]
    [InlineData("@MarkBunker4U", "@MarkBunker4U")]
    [InlineData("MarkBunker4U", "@MarkBunker4U")]
    [InlineData("  MarkBunker4U  ", "@MarkBunker4U")]
    public void NormalizeHandle_SingleHandle_EnsuresAtPrefix(string input, string expected)
    {
        // Arrange

        // Act
        var result = PersonFactory.NormalizeHandle(input, SocialNetwork.Twitter);

        // Assert
        result.Should().Be(expected);
    }

    [Theory(DisplayName = "Each space-delimited person handle is normalised")]
    [InlineData("@MarkBunker4U @XENUTV", "@MarkBunker4U @XENUTV")]
    [InlineData("MarkBunker4U XENUTV", "@MarkBunker4U @XENUTV")]
    [InlineData("@MarkBunker4U XENUTV", "@MarkBunker4U @XENUTV")]
    [InlineData("  MarkBunker4U   @XENUTV  ", "@MarkBunker4U @XENUTV")]
    public void NormalizeHandle_SpaceDelimited_NormalizesEachPart(string input, string expected)
    {
        // Arrange

        // Act
        var result = PersonFactory.NormalizeHandle(input, SocialNetwork.Twitter);

        // Assert
        result.Should().Be(expected);
    }

    [Fact(DisplayName = "Creating a person normalises space-delimited Twitter and Bluesky handles")]
    public void PersonFactory_Create_NormalizesSpaceDelimitedHandles()
    {
        // Arrange
        var factory = new PersonFactory();

        // Act
        var person = factory.Create(
            "Mark Bunker",
            twitterHandle: "MarkBunker4U XENUTV",
            blueskyHandle: "@mark.bsky.social other.bsky.social");

        // Assert
        person.TwitterHandle.Should().Be("@MarkBunker4U @XENUTV");
        person.BlueskyHandle.Should().Be("@mark.bsky.social @other.bsky.social");
    }
}
