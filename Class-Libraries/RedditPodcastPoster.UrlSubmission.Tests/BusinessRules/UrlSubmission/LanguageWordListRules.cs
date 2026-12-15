using System.Text;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>One broken harness rule. <see cref="Key"/> names the language, or the language pair as "a>b".</summary>
internal sealed record WordListViolation(string Key, string Message);

/// <summary>
/// The word-list rules, written as pure functions over a registry so the harness can be shown to catch a broken
/// list by running it on a synthetic registry, and run on the real one (#1797). One threshold follows from the
/// detector's margin rule (at least 3 hits, 2 distinct matched words, 2 more hits than the runner-up): a list
/// needs at least 2 words no other list holds to win alone. The pairwise and shared-word thresholds are
/// conservative engineering judgements for lists of 10-13 words, not consequences of the margin rule. A subset
/// list can never beat its sibling, which does follow from it.
/// </summary>
internal static class LanguageWordListRules
{
    /// <summary>Existing lists with fewer than <see cref="MinimumUniqueWords"/> unique words. Tracked in #1815; remove when fixed.</summary>
    internal static readonly string[] KnownFewUniqueWordLists = ["da", "no"];

    /// <summary>Existing ordered pairs with too few distinctive words. Tracked in #1815; remove when fixed.</summary>
    internal static readonly string[] KnownFewDistinctivePairs = ["da>no", "no>da"];

    /// <summary>Ticket #1797: each new list holds 10-13 function words.</summary>
    internal const int MinimumWords = 10;

    internal const int MaximumWords = 13;

    /// <summary>Derived from the margin rule: 2 distinct matched words and 3 hits is the least that can win alone.</summary>
    internal const int MinimumUniqueWords = 2;

    /// <summary>Conservative judgement: words one list holds that a given other list lacks.</summary>
    internal const int MinimumDistinctiveAgainstSibling = 2;

    /// <summary>
    /// Conservative judgement: shared words a new or flagged list may have with any one other list. Zero is the
    /// siSwati precedent; two still leaves at least 8 of 10 words distinctive.
    /// </summary>
    internal const int MaximumSharedForNewLists = 2;

    internal static IReadOnlyList<WordListViolation> SizeViolations(IReadOnlyDictionary<string, string[]> registry) =>
        registry
            .Where(pair => pair.Value.Length < MinimumWords || pair.Value.Length > MaximumWords)
            .Select(pair => new WordListViolation(
                pair.Key,
                $"{pair.Key} has {pair.Value.Length} words; allowed {MinimumWords}-{MaximumWords}."))
            .ToArray();

    /// <summary>Empty, whitespace, duplicate, not lowercase, not one token, or not Unicode-composed entries.</summary>
    internal static IReadOnlyList<WordListViolation> FormatViolations(IReadOnlyDictionary<string, string[]> registry)
    {
        var violations = new List<WordListViolation>();
        foreach (var (code, words) in registry)
        {
            if (code.Length is < 2 or > 3 || code.Any(ch => !char.IsAsciiLetterLower(ch)))
            {
                violations.Add(new WordListViolation(code, $"Language key '{code}' is not a 2-3 letter lowercase code."));
            }

            foreach (var word in words)
            {
                if (string.IsNullOrWhiteSpace(word))
                {
                    violations.Add(new WordListViolation(code, $"{code} has an empty or whitespace entry."));
                    continue;
                }

                // The detector splits text on every non-letter, lowercases it and drops one-letter tokens, so an
                // entry with a space, digit, apostrophe or hyphen, or a single letter, can never be matched.
                if (word.Any(ch => !char.IsLetter(ch)))
                {
                    violations.Add(new WordListViolation(code, $"{code} entry '{word}' is not a single run of letters."));
                }

                if (word.Length < 2)
                {
                    violations.Add(new WordListViolation(code, $"{code} entry '{word}' is one letter and is never tokenised."));
                }

                if (word != word.ToLowerInvariant())
                {
                    violations.Add(new WordListViolation(code, $"{code} entry '{word}' is not lowercase."));
                }

                if (!word.IsNormalized(NormalizationForm.FormC))
                {
                    violations.Add(new WordListViolation(code, $"{code} entry '{word}' is not in Unicode form C."));
                }
            }

            foreach (var duplicate in words.GroupBy(word => word, StringComparer.Ordinal).Where(group => group.Count() > 1))
            {
                violations.Add(new WordListViolation(code, $"{code} lists '{duplicate.Key}' {duplicate.Count()} times."));
            }
        }

        return violations;
    }

    /// <summary>Languages with fewer than <see cref="MinimumUniqueWords"/> words that no other list holds.</summary>
    internal static IReadOnlyList<WordListViolation> UniqueWordViolations(IReadOnlyDictionary<string, string[]> registry) =>
        registry.Keys
            .Select(code => (Code: code, Unique: UniqueTo(registry, code)))
            .Where(row => row.Unique.Length < MinimumUniqueWords)
            .Select(row => new WordListViolation(
                row.Code,
                $"{row.Code} has {row.Unique.Length} words unique to it; needs {MinimumUniqueWords}."))
            .ToArray();

    /// <summary>A list that is equal to, or inside, a sibling's can never beat that sibling.</summary>
    internal static IReadOnlyList<WordListViolation> SubsetViolations(IReadOnlyDictionary<string, string[]> registry) =>
        OrderedPairs(registry)
            .Where(pair => registry[pair.A].All(word => registry[pair.B].Contains(word)))
            .Select(pair => new WordListViolation(
                $"{pair.A}>{pair.B}",
                $"{pair.A}'s words are all in {pair.B}'s list, so text in {pair.A} can never win over {pair.B}."))
            .ToArray();

    /// <summary>Ordered pairs where the first list has fewer than <see cref="MinimumDistinctiveAgainstSibling"/> words the second lacks.</summary>
    internal static IReadOnlyList<WordListViolation> DistinctiveViolations(IReadOnlyDictionary<string, string[]> registry) =>
        OrderedPairs(registry)
            .Select(pair => (pair.A, pair.B, Distinctive: registry[pair.A].Count(word => !registry[pair.B].Contains(word))))
            .Where(row => row.Distinctive < MinimumDistinctiveAgainstSibling)
            .Select(row => new WordListViolation(
                $"{row.A}>{row.B}",
                $"{row.A} has {row.Distinctive} words that {row.B} lacks; needs {MinimumDistinctiveAgainstSibling}."))
            .ToArray();

    /// <summary>The stricter ceiling for new or flagged lists: shared words with any one other list.</summary>
    internal static IReadOnlyList<WordListViolation> SharedWordViolations(
        IReadOnlyDictionary<string, string[]> registry,
        IEnumerable<string> strictCodes) =>
        strictCodes
            .SelectMany(code => registry.Keys.Where(other => other != code).Select(other => (A: code, B: other)))
            .Select(pair => (pair.A, pair.B, Shared: registry[pair.A].Count(word => registry[pair.B].Contains(word))))
            .Where(row => row.Shared > MaximumSharedForNewLists)
            .Select(row => new WordListViolation(
                $"{row.A}>{row.B}",
                $"{row.A} shares {row.Shared} words with {row.B}; a new list may share at most {MaximumSharedForNewLists}."))
            .ToArray();

    internal static string[] UniqueTo(IReadOnlyDictionary<string, string[]> registry, string code) =>
        registry[code]
            .Where(word => registry.Where(pair => pair.Key != code).All(pair => !pair.Value.Contains(word)))
            .ToArray();

    private static IEnumerable<(string A, string B)> OrderedPairs(IReadOnlyDictionary<string, string[]> registry)
    {
        var codes = registry.Keys.Order(StringComparer.Ordinal).ToArray();
        return codes.SelectMany(a => codes.Where(b => b != a).Select(b => (a, b)));
    }

    internal static string Describe(IEnumerable<WordListViolation> violations) =>
        string.Join(Environment.NewLine, violations.Select(violation => violation.Message));

}
