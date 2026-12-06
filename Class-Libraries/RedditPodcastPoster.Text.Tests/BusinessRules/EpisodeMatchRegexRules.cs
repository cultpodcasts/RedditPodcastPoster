using FluentAssertions;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.Text.Tests.BusinessRules;

/// <summary>#1675: an episode-match regex is validated before it is stored.</summary>
public class EpisodeMatchRegexRules
{
    [Theory(DisplayName =
        "A blank pattern (which clears the regex), or one that compiles and has an episodematch or title group, is valid.")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"(?i)\b(?:ep|episode)\s*#?\s*(?'episodematch'\d+)")]
    [InlineData(@"^(?<title>.+?)\s*\(\d+\)$")]
    public void Valid_patterns_are_accepted(string pattern)
    {
        // Arrange / Act
        var valid = EpisodeMatchRegexes.TryValidate(pattern, out var error);

        // Assert
        valid.Should().BeTrue();
        error.Should().BeNull();
    }

    [Fact(DisplayName = "A null pattern is valid: nothing is being set.")]
    public void Null_pattern_is_accepted()
    {
        // Arrange / Act
        var valid = EpisodeMatchRegexes.TryValidate(null, out var error);

        // Assert
        valid.Should().BeTrue();
        error.Should().BeNull();
    }

    [Fact(DisplayName = "A pattern that does not compile is rejected with the parser's message.")]
    public void Uncompilable_pattern_is_rejected()
    {
        // Arrange / Act
        var valid = EpisodeMatchRegexes.TryValidate(@"\bep\s*(?'episodematch'\d+", out var error);

        // Assert
        valid.Should().BeFalse();
        error.Should().StartWith("The pattern is not a valid regular expression");
    }

    [Theory(DisplayName =
        "A pattern with neither an episodematch nor a title group is rejected, because it can never pair two episodes.")]
    [InlineData(@"(?i)\bep\s*\d+")]
    [InlineData(@"(?i)\bep\s*(?'number'\d+)")]
    public void Pattern_without_a_named_group_is_rejected(string pattern)
    {
        // Arrange / Act
        var valid = EpisodeMatchRegexes.TryValidate(pattern, out var error);

        // Assert
        valid.Should().BeFalse();
        error.Should().Contain(EpisodeMatchRegexes.EpisodeMatchGroup).And.Contain(EpisodeMatchRegexes.TitleGroup);
    }

    [Fact(DisplayName =
        "TryCreate returns null for a blank or uncompilable pattern, and for a real one a regex with the match timeout " +
        "that is built once and shared for the same pattern.")]
    public void TryCreate_applies_the_match_timeout_and_caches()
    {
        // Arrange
        const string pattern = @"(?'episodematch'\d+)";

        // Act
        var blank = EpisodeMatchRegexes.TryCreate(" ");
        var broken = EpisodeMatchRegexes.TryCreate(@"\bep\s*(?'episodematch'\d+");
        var first = EpisodeMatchRegexes.TryCreate(pattern);
        var second = EpisodeMatchRegexes.TryCreate(pattern);

        // Assert
        blank.Should().BeNull();
        broken.Should().BeNull();
        first!.MatchTimeout.Should().Be(DescriptionRegexTokens.MatchTimeout);
        second.Should().BeSameAs(first);
    }
}
