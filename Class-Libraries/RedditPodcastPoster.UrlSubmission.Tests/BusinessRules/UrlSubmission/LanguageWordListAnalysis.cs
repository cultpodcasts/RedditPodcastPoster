using System.Text;
using RedditPodcastPoster.UrlSubmission.Languages;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>
/// Reads the <see cref="CatalogueLanguageDetector.LatinWords"/> registry and computes how its lists overlap,
/// and builds sample texts from one language's words for confusion tests (#1797). Reusable for any
/// future list: nothing here names a language.
/// </summary>
internal static class LanguageWordListAnalysis
{
    /// <summary>The detector's English code returns no language by design, whatever the text.</summary>
    internal const string EnglishCode = "en";

    internal static IReadOnlyDictionary<string, string[]> Registry => CatalogueLanguageDetector.LatinWords;

    internal static IReadOnlyList<string> Codes => Registry.Keys.Order(StringComparer.Ordinal).ToArray();

    /// <summary>Words that are in both lists, in the first list's order.</summary>
    internal static string[] Shared(string a, string b) =>
        Registry[a].Where(word => Registry[b].Contains(word)).ToArray();

    /// <summary>Words of <paramref name="a"/> that <paramref name="b"/> does not hold.</summary>
    internal static string[] DistinctiveAgainst(string a, string b) =>
        Registry[a].Where(word => !Registry[b].Contains(word)).ToArray();

    /// <summary>Words of <paramref name="a"/> that no other registered list holds.</summary>
    internal static string[] UniqueToLanguage(string a) =>
        Registry[a]
            .Where(word => Registry.Where(pair => pair.Key != a).All(pair => !pair.Value.Contains(word)))
            .ToArray();

    internal static IEnumerable<(string A, string B)> OrderedPairs() =>
        Codes.SelectMany(a => Codes.Where(b => b != a).Select(b => (a, b)));

    internal static CatalogueLanguageTexts AsTexts(string text) =>
        CatalogueLanguageTexts.From(
            parentTitle: null,
            parentDescription: null,
            childTitle: text,
            childDescription: null,
            parentNoun: "Podcast",
            childNoun: "Episode");

    /// <summary>
    /// Sample texts made only of <paramref name="a"/>'s words, to check against <paramref name="b"/>.
    /// A text built from A's words scores at least as many hits for A as for any other list, so the
    /// detector's margin rule means the answer may only be A or no language, never B.
    /// </summary>
    internal static IEnumerable<(string Shape, string Text)> SentencesFrom(string a, string b)
    {
        var words = Registry[a];
        yield return ("all words in order", string.Join(' ', words));
        yield return ("all words reversed", string.Join(' ', words.Reverse()));
        yield return ("every word twice", string.Join(' ', words.Concat(words)));

        var distinctive = DistinctiveAgainst(a, b);
        if (distinctive.Length > 0)
        {
            yield return ($"words {b} lacks, twice", string.Join(' ', distinctive.Concat(distinctive)));
        }

        var shared = Shared(a, b);
        if (shared.Length > 0)
        {
            yield return ($"words shared with {b}, repeated", Repeat(shared, 6));
        }
    }

    /// <summary>A text of the words shared by two lists, long enough to clear the hit count (3).</summary>
    internal static string SharedOnlyText(string a, string b) => Repeat(Shared(a, b), 6);

    private static string Repeat(string[] words, int minimumTokens)
    {
        var tokens = new List<string>();
        while (tokens.Count < minimumTokens)
        {
            tokens.AddRange(words);
        }

        return string.Join(' ', tokens);
    }

    /// <summary>A plain-text matrix of shared words per language pair, for the test output and the PR body.</summary>
    internal static string OverlapReport()
    {
        var report = new StringBuilder();
        foreach (var code in Codes)
        {
            report.AppendLine(
                $"{code}: {Registry[code].Length} words, {UniqueToLanguage(code).Length} unique to it");
        }

        report.AppendLine();
        report.AppendLine("Pairs that share at least one word (code, code, shared count, shared words):");
        foreach (var (a, b) in OrderedPairs().Where(pair => string.CompareOrdinal(pair.A, pair.B) < 0))
        {
            var shared = Shared(a, b);
            if (shared.Length > 0)
            {
                report.AppendLine($"{a} {b} {shared.Length}: {string.Join(", ", shared)}");
            }
        }

        return report.ToString();
    }
}
