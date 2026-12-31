using System.Net;
using System.Text.RegularExpressions;

namespace RedditPodcastPoster.Episodes.Matching;

/// <summary>
/// What a title and description say about which episode they are, for <see cref="LatePublicationCorpus"/>. The
/// readings are the ones measured by the replay on #2301.
/// </summary>
internal static partial class LatePublicationText
{
    private static readonly string[] NumberWords =
    [
        "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve",
        "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen", "twenty"
    ];

    private static readonly Dictionary<string, int> Roman = new(StringComparer.OrdinalIgnoreCase)
    {
        ["i"] = 1, ["ii"] = 2, ["iii"] = 3, ["iv"] = 4, ["v"] = 5, ["vi"] = 6, ["vii"] = 7, ["viii"] = 8,
        ["ix"] = 9, ["x"] = 10
    };

    private static readonly HashSet<string> StopWords =
    [
        "the", "a", "an", "and", "or", "of", "to", "in", "on", "for", "with", "is", "are", "it", "its", "this",
        "that", "from", "by", "at", "as", "be", "how", "why", "what", "who", "when", "your", "you", "my", "our",
        "we", "i", "his", "her", "their", "vs", "podcast", "episode", "ep", "part", "pt"
    ];

    private const string NumberToken =
        @"(\d{1,4}|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|thirteen|fourteen|fifteen|sixteen|seventeen|eighteen|nineteen|twenty)";

    /// <summary>The season, episode and part numbers of a title, and the title without them.</summary>
    public static (HashSet<int> Seasons, HashSet<int> Numbers, HashSet<int> Parts, string Remainder) Markers(
        string title)
    {
        var seasons = new HashSet<int>();
        var numbers = new HashSet<int>();
        var parts = new HashSet<int>();
        // "S4E9pt1": a part glued to a number is split off, so both are read.
        var text = GluedPart().Replace(WebUtility.HtmlDecode(title), " ");

        // "[3/6]" is a part number, only when the first number does not exceed the second ("[24/7]" is not one).
        text = BracketPart().Replace(text, m =>
        {
            var part = int.Parse(m.Groups[1].Value);
            if (part > int.Parse(m.Groups[2].Value))
            {
                return m.Value;
            }

            parts.Add(part);
            return " ";
        });
        text = Part().Replace(text, m =>
        {
            var value = Value(m.Groups.Cast<Group>().Skip(1).First(g => g.Success).Value);
            if (value >= 0)
            {
                parts.Add(value);
            }

            return " ";
        });
        text = SeasonEpisode().Replace(text, m =>
        {
            seasons.Add(int.Parse(m.Groups[1].Value));
            numbers.Add(int.Parse(m.Groups[2].Value));
            return " | ";
        });
        text = Season().Replace(text, m =>
        {
            seasons.Add(int.Parse(m.Groups[1].Value));
            return " | ";
        });
        text = Marked().Replace(text, m =>
        {
            numbers.Add(Value(m.Groups[1].Value));
            return " | ";
        });
        text = Leading().Replace(text, m =>
        {
            numbers.Add(int.Parse(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value));
            return " ";
        });
        return (seasons, numbers, parts, text);
    }

    /// <summary>The separated pieces of a title (series tags and the like), normalised.</summary>
    public static IEnumerable<string> Segments(string remainder) =>
        Segment().Split(remainder).Select(Normalise).Where(s => s.Length > 0);

    /// <summary>The description's sentences, normalised, without those holding a link.</summary>
    public static IEnumerable<string> Sentences(string? description)
    {
        foreach (var raw in SentenceBreak().Split(description ?? string.Empty))
        {
            var line = Tags().Replace(raw, " ");
            if (line.Contains("http", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("www.", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var normalised = Normalise(line);
            if (normalised.Length > 0)
            {
                yield return normalised;
            }
        }
    }

    public static IEnumerable<string> ContentWords(string text) =>
        text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !StopWords.Contains(w));

    public static string Normalise(string text) =>
        NonWord().Replace(WebUtility.HtmlDecode(text).ToLowerInvariant().Replace("'", "").Replace("’", ""), " ")
            .Trim();

    private static int Value(string token) =>
        int.TryParse(token, out var number) ? number :
        Array.IndexOf(NumberWords, token.ToLowerInvariant()) is var index and >= 0 ? index + 1 :
        Roman.GetValueOrDefault(token, -1);

    [GeneratedRegex(@"\bS(\d{1,2})\s?[:\.]?\s?E(\d{1,4})\b", RegexOptions.IgnoreCase)]
    private static partial Regex SeasonEpisode();

    [GeneratedRegex(@"\bseason\s*(\d{1,2})\b", RegexOptions.IgnoreCase)]
    private static partial Regex Season();

    [GeneratedRegex(@"(?:\b(?:episode|ep)\b\.?\s*#?\s*|#\s*)" + NumberToken + @"\b", RegexOptions.IgnoreCase)]
    private static partial Regex Marked();

    [GeneratedRegex(@"^\s*(?:(0\d{1,3})\b|(\d{1,3})(?=\s*[\.\:\|\)]\s|\s+[\-–—]\s))")]
    private static partial Regex Leading();

    [GeneratedRegex(
        @"\b(?:part|pt)(?![a-z])\.?\s*#?\s*(\d{1,3}|[ivx]{1,4}|one|two|three|four|five|six|seven|eight|nine|ten)\b|\((\d{1,2})\s*(?:/|of)\s*\d{1,2}\)|\((\d{1,2})\)\s*$",
        RegexOptions.IgnoreCase)]
    private static partial Regex Part();

    [GeneratedRegex(@"(?<=\d)(?=(?:part|pt)(?:\.?\s*\d|(?:\.\s*|\s+)[ivx]+\b))", RegexOptions.IgnoreCase)]
    private static partial Regex GluedPart();

    [GeneratedRegex(@"\[\s*(\d{1,2})\s*(?:/|of)\s*(\d{1,2})\s*\]", RegexOptions.IgnoreCase)]
    private static partial Regex BracketPart();

    [GeneratedRegex(@"[^\p{L}\p{Nd}]+")]
    private static partial Regex NonWord();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"[\|\:\(\)\[\]]|\s[\-–—]\s|[–—]")]
    private static partial Regex Segment();

    [GeneratedRegex(@"(?<=[\.\!\?…])\s+|[\r\n]+|</p>|<br\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex SentenceBreak();
}
