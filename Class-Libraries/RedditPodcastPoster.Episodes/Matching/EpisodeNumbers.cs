using System.Text.RegularExpressions;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.Episodes.Matching;

/// <summary>What a podcast's episode-match regex says about two titles.</summary>
public enum EpisodeNumberVerdict
{
    /// <summary>No regex, or it extracted an <c>episodematch</c> from at most one title: it has no say.</summary>
    Unknown,

    /// <summary>The regex extracted an <c>episodematch</c> from both titles, they are equal, and no part marker conflicts.</summary>
    Same,

    /// <summary>The numbers differ, or they are equal but the titles carry different parts ("EP 6 Part 1" / "EP 6 Part 2").</summary>
    Different
}

/// <summary>
/// The single definition of "same episode number" for a podcast's <c>episodeMatchRegex</c> (#1675), shared by the
/// merger (<see cref="EpisodePlatformMatcher"/>), the YouTube finders and scorer, and the catalogue matcher.
/// Numbers compare numerically when both are digits ("06" is "6") and case-insensitively otherwise ("s4e41" is "S4E41").
/// </summary>
public static class EpisodeNumbers
{
    public const string EpisodeMatchGroup = EpisodeMatchRegexes.EpisodeMatchGroup;

    /// <summary>The <c>episodematch</c> group of the first match, trimmed. False on no match, no group, blank or a timeout.</summary>
    public static bool TryExtract(Regex regex, string? title, out string number)
    {
        number = string.Empty;
        if (string.IsNullOrWhiteSpace(title))
        {
            return false;
        }

        try
        {
            var match = regex.Match(title);
            var group = match.Groups[EpisodeMatchGroup];
            if (!match.Success || !group.Success || string.IsNullOrWhiteSpace(group.Value))
            {
                return false;
            }

            number = group.Value.Trim();
            return true;
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    /// <summary>Equality of two extracted numbers: numeric when both are digits, else ordinal ignoring case.</summary>
    public static bool AreSame(string left, string right)
    {
        left = left.Trim();
        right = right.Trim();
        if (left.All(char.IsAsciiDigit) && right.All(char.IsAsciiDigit) &&
            decimal.TryParse(left, out var leftNumber) && decimal.TryParse(right, out var rightNumber))
        {
            return leftNumber == rightNumber;
        }

        return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The regex decides the episode number only when it extracts one from both titles; equal numbers are still
    /// <see cref="EpisodeNumberVerdict.Different"/> when the part / trailing (N) markers conflict (#1445).
    /// </summary>
    public static EpisodeNumberVerdict Compare(string? left, string? right, Regex? episodeMatchRegex)
    {
        if (episodeMatchRegex == null ||
            !TryExtract(episodeMatchRegex, left, out var leftNumber) ||
            !TryExtract(episodeMatchRegex, right, out var rightNumber))
        {
            return EpisodeNumberVerdict.Unknown;
        }

        if (!AreSame(leftNumber, rightNumber) ||
            EpisodeTitlePartMarkers.PartsConflict(left ?? string.Empty, right ?? string.Empty))
        {
            return EpisodeNumberVerdict.Different;
        }

        return EpisodeNumberVerdict.Same;
    }

    /// <summary>
    /// Catalogue-matching veto: the regex when it speaks, otherwise the existing part / ep / # markers
    /// (<see cref="EpisodeTitlePartMarkers.Conflict"/>, #1445) exactly as before the regex was consulted.
    /// </summary>
    public static bool Conflict(string left, string right, Regex? episodeMatchRegex) =>
        Compare(left, right, episodeMatchRegex) switch
        {
            EpisodeNumberVerdict.Different => true,
            EpisodeNumberVerdict.Same => false,
            _ => EpisodeTitlePartMarkers.Conflict(left, right)
        };
}
