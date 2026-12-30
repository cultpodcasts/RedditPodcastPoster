using System.Net;
using System.Text.RegularExpressions;

namespace LatePublicationReplay;

/// <summary>One record of a show, as stored or as incoming.</summary>
public sealed record Ep(
    string Id,
    string Show,
    string Title,
    string Description,
    double? Seconds,
    bool YouTube,
    bool Spotify,
    bool Apple)
{
    public bool Removed { get; init; }
    public DateTime Release { get; init; }
    public string? YouTubeId { get; init; }
    public long? AppleShowId { get; init; }
    public long? AppleEpisodeId { get; init; }
    public bool Audio => Spotify || Apple;
    public bool Both => YouTube && Audio;
}

public sealed class Features
{
    public required Ep Ep { get; init; }
    public required int[] Seasons { get; init; }
    public required int[] Numbers { get; init; }
    public required int[] Parts { get; init; }
    public required HashSet<string> Title { get; init; }
    public required string[] Opening { get; init; }
    public required string Prefix { get; init; }
}

/// <summary>Length signal threshold, and whether a length must be unique in the show to count.</summary>
public readonly record struct Variant(double LengthSeconds, bool DistinctiveLength)
{
    public override string ToString() =>
        $"{LengthSeconds:0}s{(DistinctiveLength ? " unique" : "")}";
}

[Flags]
public enum Signals
{
    None = 0,
    Length = 1,
    Number = 2,
    Title = 4,
    Opening = 8
}

public enum Verdict
{
    NewAndPost,
    NewNoPost,
    Tie,
    Attach
}

public sealed record Decision(Verdict Verdict, Features? Target, Signals Signals);

public static partial class Rules
{
    public static readonly Variant[] Variants =
    [
        new(2, false), new(5, false), new(10, false), new(30, false), new(60, false), new(120, false),
        new(2, true), new(10, true), new(30, true), new(60, true), new(120, true)
    ];

    private static readonly string[] Words =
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

    [GeneratedRegex(@"\bS(\d{1,2})\s?[:\.]?\s?E(\d{1,4})\b", RegexOptions.IgnoreCase)]
    private static partial Regex SeasonEpisode();

    [GeneratedRegex(@"\bseason\s*(\d{1,2})\b", RegexOptions.IgnoreCase)]
    private static partial Regex Season();

    [GeneratedRegex(@"(?:\b(?:episode|ep)\b\.?\s*#?\s*|#\s*)" + NumberToken + @"\b", RegexOptions.IgnoreCase)]
    private static partial Regex Marked();

    [GeneratedRegex(@"^\s*(?:(0\d{1,3})\b|(\d{1,3})(?=\s*[\.\:\|\)]\s|\s+[\-–—]\s))")]
    private static partial Regex Leading();

    [GeneratedRegex(@"\b(?:part|pt)\b\.?\s*#?\s*(\d{1,3}|[ivx]{1,4}|one|two|three|four|five|six|seven|eight|nine|ten)\b|\((\d{1,2})\s*(?:/|of)\s*\d{1,2}\)|\((\d{1,2})\)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Part();

    [GeneratedRegex(@"[^\p{L}\p{Nd}]+")]
    private static partial Regex NonWord();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"[\|\:\(\)\[\]]|\s[\-–—]\s|[–—]")]
    private static partial Regex Segment();

    [GeneratedRegex(@"(?<=[\.\!\?…])\s+|[\r\n]+|</p>|<br\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex Sentence();

    public static string Normalise(string text) =>
        NonWord().Replace(WebUtility.HtmlDecode(text).ToLowerInvariant().Replace("'", "").Replace("’", ""), " ").Trim();

    private static int Value(string token) =>
        int.TryParse(token, out var n) ? n :
        Array.IndexOf(Words, token.ToLowerInvariant()) is var i and >= 0 ? i + 1 :
        Roman.GetValueOrDefault(token, -1);

    private static (int[] Seasons, int[] Numbers, int[] Parts, string Remainder) Markers(string title)
    {
        var seasons = new HashSet<int>();
        var numbers = new HashSet<int>();
        var parts = new HashSet<int>();
        var text = WebUtility.HtmlDecode(title);

        text = Part().Replace(text, m =>
        {
            var v = Value(m.Groups.Cast<Group>().Skip(1).First(g => g.Success).Value);
            if (v >= 0)
            {
                parts.Add(v);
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
        return ([.. seasons], [.. numbers], [.. parts], text);
    }

    private static IEnumerable<string> Segments(string rest) =>
        Segment().Split(rest).Select(Normalise).Where(s => s.Length > 0);

    private static IEnumerable<string> Sentences(string description)
    {
        foreach (var raw in Sentence().Split(description))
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

    /// <summary>A show's repeated title segments and description sentences (series tags and boilerplate).</summary>
    public sealed class Show
    {
        private const int Repeats = 3;
        private readonly HashSet<string> _segments;
        private readonly HashSet<string> _sentences;
        private readonly string _name;

        public Show(string name, IReadOnlyCollection<Ep> stored)
        {
            _name = Normalise(name);
            _segments = Repeated(stored.Select(e => Segments(Markers(e.Title).Remainder)));
            _sentences = Repeated(stored.Select(e => Sentences(e.Description)));
        }

        private static HashSet<string> Repeated(IEnumerable<IEnumerable<string>> perEpisode)
        {
            var counts = new Dictionary<string, int>();
            foreach (var episode in perEpisode)
            {
                foreach (var value in episode.Distinct())
                {
                    counts[value] = counts.GetValueOrDefault(value) + 1;
                }
            }

            return counts.Where(x => x.Value >= Repeats).Select(x => x.Key).ToHashSet();
        }

        public Features Of(Ep ep)
        {
            var (seasons, numbers, parts, rest) = Markers(ep.Title);
            var title = Segments(rest)
                .Where(s => !_segments.Contains(s))
                .Select(s => _name.Length > 0 ? $" {s} ".Replace($" {_name} ", " ").Trim() : s)
                .SelectMany(s => s.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .Where(w => !StopWords.Contains(w))
                .ToHashSet();
            var sentences = Sentences(ep.Description).Where(s => !_sentences.Contains(s)).ToArray();
            return new Features
            {
                Ep = ep,
                Seasons = seasons,
                Numbers = numbers,
                Parts = parts,
                Title = title,
                Opening = sentences.Where(s => s.Count(c => c == ' ') >= 7).Take(3).ToArray(),
                Prefix = FirstWords(string.Join(' ', sentences), 12)
            };
        }

        private static string FirstWords(string text, int count)
        {
            var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return words.Length < count ? "" : string.Join(' ', words.Take(count));
        }
    }

    private static bool Differ(int[] a, int[] b) => a.Length > 0 && b.Length > 0 && !a.Intersect(b).Any();

    public static double? Gap(Ep a, Ep b) =>
        a.Seconds is > 0 && b.Seconds is > 0 ? Math.Abs(a.Seconds.Value - b.Seconds.Value) : null;

    public static bool RuledOut(Features a, Features b)
    {
        if (Differ(a.Numbers, b.Numbers) || Differ(a.Parts, b.Parts) || Differ(a.Seasons, b.Seasons))
        {
            return true;
        }

        return Gap(a.Ep, b.Ep) is { } gap &&
               gap > Math.Max(120, 0.03 * Math.Max(a.Ep.Seconds!.Value, b.Ep.Seconds!.Value));
    }

    public static bool TitleAgrees(Features a, Features b)
    {
        if (a.Title.Count == 0 || b.Title.Count == 0)
        {
            return false;
        }

        var (small, large) = a.Title.Count <= b.Title.Count ? (a.Title, b.Title) : (b.Title, a.Title);
        var shared = 0;
        foreach (var word in small)
        {
            if (large.Contains(word))
            {
                shared++;
            }
        }

        if (shared == 0)
        {
            return false;
        }

        return shared == large.Count ||
               2.0 * shared / (small.Count + large.Count) >= 0.6 ||
               (small.Count >= 3 && shared >= 0.8 * small.Count);
    }

    public static bool NumberAgrees(Features a, Features b) =>
        a.Numbers.Length > 0 && b.Numbers.Length > 0 && a.Numbers.Intersect(b.Numbers).Any() &&
        !Differ(a.Seasons, b.Seasons);

    public static bool OpeningAgrees(Features a, Features b)
    {
        if (a.Prefix.Length > 0 && a.Prefix == b.Prefix)
        {
            return true;
        }

        foreach (var sentence in a.Opening)
        {
            if (Array.IndexOf(b.Opening, sentence) >= 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Compares one incoming record with a show. <paramref name="stored"/> is every stored record of the show
    /// (used to tell distinctive signals from repeated ones); candidates are those that <paramref name="lacks"/>
    /// accepts. Returns one decision per variant. Release dates are never read.
    /// </summary>
    public static Decision[] Decide(Features incoming, IReadOnlyList<Features> stored, Func<Features, bool> lacks)
    {
        var titleCount = 0;
        var openingCount = 0;
        var numberCount = 0;
        var lengthCounts = new int[Variants.Length];
        var hits = new List<(Features Candidate, Signals Text, double? Gap)>();

        foreach (var other in stored)
        {
            if (ReferenceEquals(other.Ep, incoming.Ep))
            {
                continue;
            }

            var text = Signals.None;
            if (TitleAgrees(incoming, other))
            {
                titleCount++;
                text |= Signals.Title;
            }

            if (OpeningAgrees(incoming, other))
            {
                openingCount++;
                text |= Signals.Opening;
            }

            if (NumberAgrees(incoming, other))
            {
                numberCount++;
                text |= Signals.Number;
            }

            var gap = Gap(incoming.Ep, other.Ep);
            for (var v = 0; v < Variants.Length; v++)
            {
                if (gap <= Variants[v].LengthSeconds)
                {
                    lengthCounts[v]++;
                }
            }

            if ((text != Signals.None || gap <= 120) && lacks(other) && !RuledOut(incoming, other))
            {
                hits.Add((other, text, gap));
            }
        }

        var distinctive = (titleCount == 1 ? Signals.Title : 0) |
                          (openingCount == 1 ? Signals.Opening : 0) |
                          (numberCount == 1 ? Signals.Number : 0);

        var decisions = new Decision[Variants.Length];
        for (var v = 0; v < Variants.Length; v++)
        {
            var variant = Variants[v];
            var lengthCounts1 = !variant.DistinctiveLength || lengthCounts[v] == 1;
            var best = 0;
            var tied = false;
            Features? target = null;
            var signals = Signals.None;
            foreach (var (candidate, text, gap) in hits)
            {
                var agreed = text & distinctive;
                if (lengthCounts1 && gap <= variant.LengthSeconds)
                {
                    agreed |= Signals.Length;
                }

                var count = System.Numerics.BitOperations.PopCount((uint)agreed);
                if (count > best)
                {
                    (best, tied, target, signals) = (count, false, candidate, agreed);
                }
                else if (count == best && count > 0)
                {
                    tied = true;
                }
            }

            decisions[v] = best switch
            {
                0 => new Decision(Verdict.NewAndPost, null, Signals.None),
                1 => new Decision(Verdict.NewNoPost, target, signals),
                _ when tied => new Decision(Verdict.Tie, target, signals),
                _ => new Decision(Verdict.Attach, target, signals)
            };
        }

        return decisions;
    }
}
