using System.Text.RegularExpressions;
using FluentAssertions;
using RedditPodcastPoster.Episodes.Matching;

namespace RedditPodcastPoster.Episodes.Tests.BusinessRules.Matching;

/// <summary>#1675: the one episode-number comparison shared by the merger, the YouTube finders and the catalogue matcher.</summary>
public class EpisodeNumbersRules
{
    private static readonly Regex DigitsRegex = new(
        @"(?i)\b(?:ep|episode)\s*#?\s*(?'episodematch'\d+)", RegexOptions.CultureInvariant);

    private static readonly Regex CodeRegex = new(
        @"(?i)\b(?'episodematch's\d+e\d+)\b", RegexOptions.CultureInvariant);

    [Theory(DisplayName =
        "With the podcast regex, the episodematch of each title decides: equal (numerically, ignoring leading zeros) is " +
        "Same and different is Different, so \"S4 Ep41: EP 41\" is episode 41 and never episode 6 or 4.")]
    [InlineData("S4 Ep41: EP 41", "EP 6 - Alpha topic", EpisodeNumberVerdict.Different)]
    [InlineData("S4 Ep41: EP 41", "EP 4 - Alpha topic", EpisodeNumberVerdict.Different)]
    [InlineData("S4 Ep41: EP 41", "EP 41 - Alpha topic", EpisodeNumberVerdict.Same)]
    [InlineData("EP 06 - one", "episode 6: two", EpisodeNumberVerdict.Same)]
    [InlineData("EP 24", "EP 24", EpisodeNumberVerdict.Same)]
    public void With_a_regex_the_episodematch_decides(string left, string right, EpisodeNumberVerdict expected)
    {
        // Arrange / Act
        var verdict = EpisodeNumbers.Compare(left, right, DigitsRegex);

        // Assert
        verdict.Should().Be(expected);
    }

    [Theory(DisplayName =
        "A non-numeric episode number compares ignoring case, so \"s4e41\" is the same episode as \"S4E41\".")]
    [InlineData("Show s4e41 story", "Show S4E41 story", EpisodeNumberVerdict.Same)]
    [InlineData("Show s4e41 story", "Show S4E42 story", EpisodeNumberVerdict.Different)]
    public void Non_numeric_numbers_compare_ignoring_case(string left, string right, EpisodeNumberVerdict expected)
    {
        // Arrange / Act
        var verdict = EpisodeNumbers.Compare(left, right, CodeRegex);

        // Assert
        verdict.Should().Be(expected);
    }

    [Theory(DisplayName =
        "The same episode number does not make two titles the Same episode when a part or trailing (N) marker " +
        "conflicts: a regex Same never overrides the #1445 part veto.")]
    [InlineData("EP 6 - Alpha topic Part 1", "EP 6 - Alpha topic Part 2")]
    [InlineData("EP 6 - Alpha topic (1)", "EP 6 - Alpha topic (2)")]
    [InlineData("EP 6 - Alpha topic Pt. 1", "EP 6 - Alpha topic Pt. 3")]
    public void Part_conflicts_override_a_matching_number(string left, string right)
    {
        // Arrange / Act
        var verdict = EpisodeNumbers.Compare(left, right, DigitsRegex);
        var conflict = EpisodeNumbers.Conflict(left, right, DigitsRegex);

        // Assert
        verdict.Should().Be(EpisodeNumberVerdict.Different);
        conflict.Should().BeTrue();
    }

    [Theory(DisplayName =
        "When the regex extracts an episodematch from only one title, or from neither, the verdict is Unknown " +
        "and the ep / # / part markers decide the conflict exactly as they did before the regex was consulted.")]
    [InlineData("A plain title", "EP 6 - a video")]
    [InlineData("EP 6 - one", "A plain title")]
    [InlineData("A plain title", "Another plain title")]
    public void Without_two_extracted_numbers_the_regex_does_not_decide(string left, string right)
    {
        // Arrange / Act
        var verdict = EpisodeNumbers.Compare(left, right, DigitsRegex);

        // Assert
        verdict.Should().Be(EpisodeNumberVerdict.Unknown);
    }

    [Theory(DisplayName =
        "Without a regex Compare is always Unknown and Conflict is only the existing ep / episode / # / part marker veto, " +
        "so podcasts without an episodeMatchRegex keep their existing behaviour.")]
    [InlineData("Show ep 3: story", "Show episode 4: story", true)]
    [InlineData("Show Episode 12 story", "Show ep. 12 story", false)]
    [InlineData("Show story", "Other story", false)]
    public void Without_a_regex_only_the_existing_marker_veto_applies(string left, string right, bool conflict)
    {
        // Arrange / Act
        var verdict = EpisodeNumbers.Compare(left, right, episodeMatchRegex: null);
        var actual = EpisodeNumbers.Conflict(left, right, episodeMatchRegex: null);

        // Assert
        verdict.Should().Be(EpisodeNumberVerdict.Unknown);
        actual.Should().Be(conflict);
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
