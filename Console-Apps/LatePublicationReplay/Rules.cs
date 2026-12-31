using System.Net;
using System.Numerics;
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
    public required HashSet<string> RareTitle { get; init; }
    public required string[] Opening { get; init; }
    public required string Prefix { get; init; }
    public required HashSet<int> Run8 { get; init; }
    public required HashSet<int> Run5 { get; init; }
    public required HashSet<string> Sentences { get; init; }
    public required HashSet<string> Lead { get; init; }
    public required HashSet<string> RareWords { get; init; }
}

/// <summary>Which kinds of text agreement a pair shows, and whether its numbers agree.</summary>
[Flags]
public enum Match
{
    None = 0,
    Title = 1,
    TitleRareWords = 2,
    TitleInDescription = 4,
    Opening = 8,
    Run8 = 16,
    Run5 = 32,
    AnySentence = 64,
    RareWords = 128,
    Number = 256
}

/// <summary>
/// One rule set. <see cref="VetoSeconds"/> and <see cref="VetoShare"/> rule a candidate out when the lengths differ by
/// more than the greater of the two (null: length never rules out).
/// </summary>
public sealed record Config(string Name, double? VetoSeconds, double VetoShare, Match Title, Match Opening,
    bool BracketParts = true)
{
    /// <summary>
    /// False: the kinds of agreement in a mask are one signal, unique only when one stored episode agrees by any of
    /// them. True: each kind is judged alone, so a looser kind can add a signal and never takes one away.
    /// </summary>
    public bool EachKindAlone { get; init; }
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
    /// <summary>Jon's choice (#2301): length counts within this, and only when no other episode of the show is as close.</summary>
    public const double LengthSeconds = 10;

    private const int Kinds = 9;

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

    // "[3/6]": only when the first number does not exceed the second, so "[24/7]" is not a part.
    [GeneratedRegex(@"\[\s*(\d{1,2})\s*(?:/|of)\s*(\d{1,2})\s*\]", RegexOptions.IgnoreCase)]
    private static partial Regex BracketPart();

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

    private static (int[] Seasons, int[] Numbers, int[] Parts, int[] BracketParts, string Remainder) Markers(string title)
    {
        var seasons = new HashSet<int>();
        var numbers = new HashSet<int>();
        var parts = new HashSet<int>();
        var bracketParts = new HashSet<int>();
        var text = WebUtility.HtmlDecode(title);

        text = BracketPart().Replace(text, m =>
        {
            var part = int.Parse(m.Groups[1].Value);
            if (part > int.Parse(m.Groups[2].Value))
            {
                return m.Value;
            }

            bracketParts.Add(part);
            return " ";
        });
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
        return ([.. seasons], [.. numbers], [.. parts], [.. bracketParts], text);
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

    private static IEnumerable<string> ContentWords(string text) =>
        text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !StopWords.Contains(w));

    /// <summary>A show's repeated title segments, description sentences and words.</summary>
    public sealed class Show
    {
        private const int Repeats = 3;
        private const int RareIn = 2;
        private readonly HashSet<string> _segments;
        private readonly HashSet<string> _sentences;
        private readonly Dictionary<string, int> _titleWords;
        private readonly Dictionary<string, int> _descriptionWords;
        private readonly string _name;

        public Show(string name, IReadOnlyCollection<Ep> stored)
        {
            _name = Normalise(name);
            _segments = Repeated(stored.Select(e => Segments(Markers(e.Title).Remainder)));
            _sentences = Repeated(stored.Select(e => Sentences(e.Description)));
            _titleWords = Counts(stored.Select(e => ContentWords(Normalise(e.Title))));
            _descriptionWords = Counts(stored.Select(e => Sentences(e.Description).SelectMany(ContentWords)));
        }

        private static Dictionary<string, int> Counts(IEnumerable<IEnumerable<string>> perEpisode)
        {
            var counts = new Dictionary<string, int>();
            foreach (var episode in perEpisode)
            {
                foreach (var value in episode.Distinct())
                {
                    counts[value] = counts.GetValueOrDefault(value) + 1;
                }
            }

            return counts;
        }

        private static HashSet<string> Repeated(IEnumerable<IEnumerable<string>> perEpisode) =>
            Counts(perEpisode).Where(x => x.Value >= Repeats).Select(x => x.Key).ToHashSet();

        public Features Of(Ep ep)
        {
            var (seasons, numbers, parts, bracketParts, rest) = Markers(ep.Title);
            var title = Segments(rest)
                .Where(s => !_segments.Contains(s))
                .Select(s => _name.Length > 0 ? $" {s} ".Replace($" {_name} ", " ").Trim() : s)
                .SelectMany(ContentWords)
                .ToHashSet();
            var sentences = Sentences(ep.Description).Where(s => !_sentences.Contains(s)).ToArray();
            var words = string.Join(' ', sentences).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var lead = words.Take(100).ToArray();
            return new Features
            {
                Ep = ep,
                Seasons = seasons,
                Numbers = numbers,
                Parts = [.. parts, .. bracketParts.Select(p => p + 1000)],
                Title = title,
                RareTitle = title.Where(w => w.Length >= 4 && _titleWords.GetValueOrDefault(w) <= RareIn).ToHashSet(),
                Opening = sentences.Where(s => s.Count(c => c == ' ') >= 7).Take(3).ToArray(),
                Prefix = words.Length < 12 ? "" : string.Join(' ', words.Take(12)),
                Run8 = Runs(lead, 8),
                Run5 = Runs(lead, 5),
                Sentences = sentences.Where(s => s.Count(c => c == ' ') >= 7).ToHashSet(),
                Lead = lead.ToHashSet(),
                RareWords = words.Where(w => w.Length >= 4 && !StopWords.Contains(w) &&
                                             _descriptionWords.GetValueOrDefault(w) <= RareIn).ToHashSet()
            };
        }

        private static HashSet<int> Runs(string[] words, int length)
        {
            var runs = new HashSet<int>();
            for (var i = 0; i + length <= words.Length; i++)
            {
                runs.Add(string.GetHashCode(string.Join(' ', words, i, length), StringComparison.Ordinal));
            }

            return runs;
        }
    }

    // Parts written "[3/6]" are stored offset by 1000, so a rule set can read or ignore them.
    private static int[] PartsOf(Features f, bool brackets) => brackets
        ? [.. f.Parts.Select(p => p % 1000)]
        : [.. f.Parts.Where(p => p < 1000)];

    private static bool Differ(int[] a, int[] b) => a.Length > 0 && b.Length > 0 && !a.Intersect(b).Any();

    public static double? Gap(Ep a, Ep b) =>
        a.Seconds is > 0 && b.Seconds is > 0 ? Math.Abs(a.Seconds.Value - b.Seconds.Value) : null;

    public static bool LengthVetoes(Ep a, Ep b, Config config) =>
        config.VetoSeconds is { } seconds && Gap(a, b) is { } gap &&
        gap > Math.Max(seconds, config.VetoShare * Math.Max(a.Seconds!.Value, b.Seconds!.Value));

    public static bool MarkersDiffer(Features a, Features b, bool brackets) =>
        Differ(a.Numbers, b.Numbers) || Differ(a.Seasons, b.Seasons) ||
        (a.Parts.Length > 0 && b.Parts.Length > 0 && Differ(PartsOf(a, brackets), PartsOf(b, brackets)));

    private static int Shared<T>(HashSet<T> a, HashSet<T> b)
    {
        var (small, large) = a.Count <= b.Count ? (a, b) : (b, a);
        var shared = 0;
        foreach (var value in small)
        {
            if (large.Contains(value))
            {
                shared++;
            }
        }

        return shared;
    }

    private static bool TitleAgrees(Features a, Features b)
    {
        var shared = Shared(a.Title, b.Title);
        if (shared == 0)
        {
            return false;
        }

        var small = Math.Min(a.Title.Count, b.Title.Count);
        var large = Math.Max(a.Title.Count, b.Title.Count);
        return shared == large || 2.0 * shared / (small + large) >= 0.6 || (small >= 3 && shared >= 0.8 * small);
    }

    private static bool TitleInDescription(Features a, Features b) =>
        a.Title.Count >= 3 && Shared(a.Title, b.Lead) >= Math.Max(3, (int)Math.Ceiling(0.8 * a.Title.Count));

    private static Match Compare(Features a, Features b)
    {
        var match = Match.None;
        if (TitleAgrees(a, b))
        {
            match |= Match.Title;
        }

        if (Shared(a.RareTitle, b.RareTitle) >= 2)
        {
            match |= Match.TitleRareWords;
        }

        if (TitleInDescription(a, b) || TitleInDescription(b, a))
        {
            match |= Match.TitleInDescription;
        }

        if (a.Prefix.Length > 0 && a.Prefix == b.Prefix || a.Opening.Any(s => Array.IndexOf(b.Opening, s) >= 0))
        {
            match |= Match.Opening;
        }

        if (a.Run5.Overlaps(b.Run5))
        {
            match |= Match.Run5;
            if (a.Run8.Overlaps(b.Run8))
            {
                match |= Match.Run8;
            }
        }

        if (a.Sentences.Overlaps(b.Sentences))
        {
            match |= Match.AnySentence;
        }

        var rare = Shared(a.RareWords, b.RareWords);
        if (rare >= 5 && rare >= 0.3 * Math.Min(a.RareWords.Count, b.RareWords.Count))
        {
            match |= Match.RareWords;
        }

        if (a.Numbers.Length > 0 && b.Numbers.Length > 0 && a.Numbers.Intersect(b.Numbers).Any() &&
            !Differ(a.Seasons, b.Seasons))
        {
            match |= Match.Number;
        }

        return match;
    }

    /// <summary>
    /// Compares one incoming record with a show. <paramref name="stored"/> is every stored record of the show (used to
    /// tell distinctive signals from repeated ones); a scenario's candidates are those its predicate accepts. Returns a
    /// decision per [scenario, rule set]. Release dates are never read.
    /// </summary>
    public static Decision[,] Decide(Features incoming, IReadOnlyList<Features> stored,
        IReadOnlyList<Func<Features, bool>> scenarios, IReadOnlyList<Config> configs)
    {
        var titleCounts = new int[configs.Count];
        var openingCounts = new int[configs.Count];
        var numberCount = 0;
        var lengthCount = 0;
        var kindCounts = new int[Kinds];
        var hits = new List<(Features Candidate, Match Match, double? Gap)>();

        foreach (var other in stored)
        {
            if (ReferenceEquals(other.Ep, incoming.Ep))
            {
                continue;
            }

            var match = Compare(incoming, other);
            var gap = Gap(incoming.Ep, other.Ep);
            if (gap <= LengthSeconds)
            {
                lengthCount++;
            }

            if ((match & Match.Number) != 0)
            {
                numberCount++;
            }

            for (var bit = 0; bit < Kinds; bit++)
            {
                kindCounts[bit] += ((int)match >> bit) & 1;
            }

            if (match != Match.None)
            {
                for (var c = 0; c < configs.Count; c++)
                {
                    if ((match & configs[c].Title) != 0)
                    {
                        titleCounts[c]++;
                    }

                    if ((match & configs[c].Opening) != 0)
                    {
                        openingCounts[c]++;
                    }
                }
            }

            if (match != Match.None || gap <= LengthSeconds)
            {
                hits.Add((other, match, gap));
            }
        }

        var decisions = new Decision[scenarios.Count, configs.Count];
        for (var c = 0; c < configs.Count; c++)
        {
            var config = configs[c];

            bool Unique(Match match, Match mask, int together)
            {
                if ((match & mask) == 0)
                {
                    return false;
                }

                if (!config.EachKindAlone)
                {
                    return together == 1;
                }

                for (var bit = 0; bit < Kinds; bit++)
                {
                    if ((((int)(match & mask) >> bit) & 1) == 1 && kindCounts[bit] == 1)
                    {
                        return true;
                    }
                }

                return false;
            }

            var allowed = hits
                .Where(h => !LengthVetoes(incoming.Ep, h.Candidate.Ep, config) &&
                            !MarkersDiffer(incoming, h.Candidate, config.BracketParts))
                .Select(h =>
                {
                    var agreed = Signals.None;
                    if (Unique(h.Match, config.Title, titleCounts[c]))
                    {
                        agreed |= Signals.Title;
                    }

                    if (Unique(h.Match, config.Opening, openingCounts[c]))
                    {
                        agreed |= Signals.Opening;
                    }

                    if (numberCount == 1 && (h.Match & Match.Number) != 0)
                    {
                        agreed |= Signals.Number;
                    }

                    if (lengthCount == 1 && h.Gap <= LengthSeconds)
                    {
                        agreed |= Signals.Length;
                    }

                    return (h.Candidate, Signals: agreed, Count: BitOperations.PopCount((uint)agreed));
                })
                .Where(h => h.Count > 0)
                .ToArray();

            for (var s = 0; s < scenarios.Count; s++)
            {
                var best = 0;
                var tied = false;
                Features? target = null;
                var signals = Signals.None;
                foreach (var hit in allowed)
                {
                    if (hit.Count < best || !scenarios[s](hit.Candidate))
                    {
                        continue;
                    }

                    if (hit.Count > best)
                    {
                        (best, tied, target, signals) = (hit.Count, false, hit.Candidate, hit.Signals);
                    }
                    else
                    {
                        tied = true;
                    }
                }

                decisions[s, c] = best switch
                {
                    0 => new Decision(Verdict.NewAndPost, null, Signals.None),
                    1 => new Decision(Verdict.NewNoPost, target, signals),
                    _ when tied => new Decision(Verdict.Tie, target, signals),
                    _ => new Decision(Verdict.Attach, target, signals)
                };
            }
        }

        return decisions;
    }
}
