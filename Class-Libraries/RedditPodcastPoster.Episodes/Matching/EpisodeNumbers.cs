using System.Text.RegularExpressions;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.Episodes.Matching;

/// <summary>What two episode titles say about whether they carry the same episode number.</summary>
public enum EpisodeNumberVerdict
{
    /// <summary>No usable number on one or both sides: the titles neither agree nor conflict.</summary>
    Unknown,

    /// <summary>The podcast's <c>episodeMatchRegex</c> extracted an <c>episodematch</c> from both titles and they are equal.</summary>
    Same,

    /// <summary>Both titles carry the same kind of number and the numbers differ: these are different episodes.</summary>
    Different
}

/// <summary>
/// Compares the episode numbers of two titles (#1675). An episode and a video of the same podcast are
/// the same episode only if they do not carry different numbers.
/// <list type="number">
/// <item>With a podcast <c>episodeMatchRegex</c>, the <c>episodematch</c> group of each title decides: equal is
/// <see cref="EpisodeNumberVerdict.Same"/>, different is <see cref="EpisodeNumberVerdict.Different"/>.</item>
/// <item>Otherwise the conservative part / ep / # markers of <see cref="EpisodeTitlePartMarkers"/> can only
/// say <see cref="EpisodeNumberVerdict.Different"/> (so "S4 Ep41: EP 41" is 41, not the 4 of "S4").</item>
/// </list>
/// </summary>
public static partial class EpisodeNumbers
{
    public const string EpisodeMatchGroup = EpisodeMatchRegexes.EpisodeMatchGroup;

    public static EpisodeNumberVerdict Compare(string? left, string? right, Regex? episodeMatchRegex)
    {
        left ??= string.Empty;
        right ??= string.Empty;
        if (episodeMatchRegex != null &&
            TryExtract(episodeMatchRegex, left, out var leftNumber) &&
            TryExtract(episodeMatchRegex, right, out var rightNumber))
        {
            return AreSame(leftNumber, rightNumber) ? EpisodeNumberVerdict.Same : EpisodeNumberVerdict.Different;
        }

        return EpisodeTitlePartMarkers.Conflict(left, right)
            ? EpisodeNumberVerdict.Different
            : EpisodeNumberVerdict.Unknown;
    }

    /// <summary>
    /// The single episode number a title states: the regex <c>episodematch</c>, else the only ep / # marker, else the
    /// first run of digits of at least <paramref name="legacyMinDigits"/> (the legacy rule, only when the title has no
    /// ep / # marker at all). Null when none.
    /// </summary>
    public static string? Primary(string? title, Regex? episodeMatchRegex, int legacyMinDigits = 1)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        if (episodeMatchRegex != null && TryExtract(episodeMatchRegex, title, out var extracted))
        {
            return Normalise(extracted);
        }

        var episodes = EpisodeTitlePartMarkers.Episodes(title);
        if (episodes.Count == 1)
        {
            return episodes.Single().ToString();
        }

        var hashes = EpisodeTitlePartMarkers.Hashes(title);
        if (hashes.Count == 1)
        {
            return hashes.Single().ToString();
        }

        if (episodes.Count > 1 || hashes.Count > 1)
        {
            return null;
        }

        var digits = FirstDigitRun().Match(title);
        return digits.Success && digits.Value.Length >= legacyMinDigits ? Normalise(digits.Value) : null;
    }

    private static bool TryExtract(Regex regex, string title, out string number)
    {
        number = string.Empty;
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

    private static bool AreSame(string left, string right) =>
        string.Equals(Normalise(left), Normalise(right), StringComparison.OrdinalIgnoreCase);

    // "06" and "6" are the same episode; an id such as "S4E41" is compared as text.
    private static string Normalise(string value) =>
        value.Length > 0 && value.All(char.IsAsciiDigit) && int.TryParse(value, out var n) ? n.ToString() : value.Trim();

    [GeneratedRegex(@"\d+", RegexOptions.CultureInvariant)]
    private static partial Regex FirstDigitRun();
}
