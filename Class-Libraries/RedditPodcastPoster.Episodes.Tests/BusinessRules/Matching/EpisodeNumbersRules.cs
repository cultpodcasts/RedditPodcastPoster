using System.Text.RegularExpressions;
using FluentAssertions;
using RedditPodcastPoster.Episodes.Matching;

namespace RedditPodcastPoster.Episodes.Tests.BusinessRules.Matching;

/// <summary>#1675: episode-number comparison for the YouTube and catalogue matchers.</summary>
public class EpisodeNumbersRules
{
    // The regex stored for the incident's podcast.
    private static readonly Regex IncidentRegex = new(
        @"(?i)\b(?:ep|episode)\s*#?\s*(?'episodematch'\d+)", RegexOptions.CultureInvariant);

    [Theory(DisplayName =
        "With the podcast regex, the episodematch of each title decides: equal (ignoring leading zeros) is Same and " +
        "different is Different, so \"S4 Ep41: EP 41\" is episode 41 and never episode 6 or 4.")]
    [InlineData("S4 Ep41: EP 41", "EP 6 - The Storyteller (Sam Vaknin Exposed) by Isla Traquair", EpisodeNumberVerdict.Different)]
    [InlineData("S4 Ep41: EP 41", "EP 4 - The Storyteller", EpisodeNumberVerdict.Different)]
    [InlineData("S4 Ep41: EP 41", "EP 41 - The Storyteller", EpisodeNumberVerdict.Same)]
    [InlineData("EP 06 - one", "episode 6: two", EpisodeNumberVerdict.Same)]
    [InlineData("EP 24", "EP 24", EpisodeNumberVerdict.Same)]
    public void With_a_regex_the_episodematch_decides(string left, string right, EpisodeNumberVerdict expected)
    {
        // Arrange / Act
        var verdict = EpisodeNumbers.Compare(left, right, IncidentRegex);

        // Assert
        verdict.Should().Be(expected);
    }

    [Theory(DisplayName =
        "When the regex extracts an episodematch from only one title, or from neither, the verdict falls back to the " +
        "ep / # markers, which can say Different but never Same.")]
    [InlineData("A plain title", "EP 6 - a video", EpisodeNumberVerdict.Unknown)]
    [InlineData("EP 6 - one", "A plain title", EpisodeNumberVerdict.Unknown)]
    [InlineData("A plain title", "Another plain title", EpisodeNumberVerdict.Unknown)]
    public void Without_two_extracted_numbers_the_regex_does_not_decide(
        string left, string right, EpisodeNumberVerdict expected)
    {
        // Arrange / Act
        var verdict = EpisodeNumbers.Compare(left, right, IncidentRegex);

        // Assert
        verdict.Should().Be(expected);
    }

    [Theory(DisplayName =
        "Without a regex, conflicting ep / episode / # markers are Different and everything else is Unknown, " +
        "never Same.")]
    [InlineData("S4 Ep41: EP 41", "EP 6 - The Storyteller", EpisodeNumberVerdict.Different)]
    [InlineData("Show ep 3: story", "Show episode 4: story", EpisodeNumberVerdict.Different)]
    [InlineData("Show Episode 12 story", "Show ep. 12 story", EpisodeNumberVerdict.Unknown)]
    [InlineData("Show story", "Other story", EpisodeNumberVerdict.Unknown)]
    public void Without_a_regex_only_marker_conflicts_are_reported(
        string left, string right, EpisodeNumberVerdict expected)
    {
        // Arrange / Act
        var verdict = EpisodeNumbers.Compare(left, right, episodeMatchRegex: null);

        // Assert
        verdict.Should().Be(expected);
    }

    [Theory(DisplayName =
        "The primary number is the regex episodematch, else the single ep / # marker (so \"S4 Ep41\" is 41, not 4), " +
        "else - only when the title has no such marker - the first run of digits at least legacyMinDigits long.")]
    [InlineData("S4 Ep41: EP 41", false, 1, "41")]
    [InlineData("S4 Ep41: EP 41", true, 1, "41")]
    [InlineData("#12: story", false, 1, "12")]
    [InlineData("Weekly 7 recap", false, 1, "7")]
    [InlineData("Weekly 7 recap", false, 2, null)]
    [InlineData("Weekly 107 recap", false, 2, "107")]
    [InlineData("Ep 3 and ep 4 combined", false, 1, null)]
    [InlineData("No numbers here", false, 1, null)]
    public void Primary_prefers_markers_over_the_first_digit_run(
        string title, bool useRegex, int legacyMinDigits, string? expected)
    {
        // Arrange
        var regex = useRegex ? IncidentRegex : null;

        // Act
        var primary = EpisodeNumbers.Primary(title, regex, legacyMinDigits);

        // Assert
        primary.Should().Be(expected);
    }

    [Fact(DisplayName =
        "A regex that times out on a title is treated as extracting nothing, so the markers decide instead of the match throwing.")]
    public void A_regex_timeout_falls_back_to_the_markers()
    {
        // Arrange
        var slow = new Regex(@"^(a+)+$(?'episodematch'x)?", RegexOptions.None, TimeSpan.FromMilliseconds(1));
        var title = new string('a', 40) + "!";

        // Act
        var verdict = EpisodeNumbers.Compare(title, "EP 6 - a video", slow);

        // Assert
        verdict.Should().Be(EpisodeNumberVerdict.Unknown);
    }
}
