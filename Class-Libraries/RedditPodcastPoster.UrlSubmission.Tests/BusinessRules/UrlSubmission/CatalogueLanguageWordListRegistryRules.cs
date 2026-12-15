using FluentAssertions;
using RedditPodcastPoster.UrlSubmission.Languages;
using Xunit;
using Xunit.Abstractions;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>
/// Every registered function-word list obeys the same shape and overlap rules, so a new list (nr, st, tn, ts,
/// ve, nso: #1797) cannot make related languages read as each other. The rules run over the real registry and,
/// to prove each one catches what it claims to, over small broken registries.
/// Only the unique-word minimum follows from the detector's margin rule; the other thresholds are conservative judgements.
/// </summary>
public class CatalogueLanguageWordListRegistryRules(ITestOutputHelper output)
{
    // Existing lists that break a rule, each held to its measured state: the matching test fails if the list is
    // fixed and still named here, or if another list starts to break the same rule.
    // es and fr predate the 10-13 size bound (the ticket sets it for new lists); they work and are not defects.
    private static readonly string[] OversizeLists = ["es", "fr"];
    // KNOWN defect, see #1815: the da and no lists share ten of eleven words. Exemptions live on LanguageWordListRules.
    private static readonly string[] FewUniqueWordLists = LanguageWordListRules.KnownFewUniqueWordLists;
    private static readonly string[] FewDistinctivePairs = LanguageWordListRules.KnownFewDistinctivePairs;

    private static IReadOnlyDictionary<string, string[]> Real => LanguageWordListAnalysis.Registry;

    private static IReadOnlyDictionary<string, string[]> Registry(params (string Code, string[] Words)[] lists) =>
        lists.ToDictionary(list => list.Code, list => list.Words, StringComparer.Ordinal);

    /// <summary>Distinct words "<paramref name="stem"/>a", "<paramref name="stem"/>b", ... for a synthetic list.</summary>
    private static string[] Words(string stem, int count) =>
        Enumerable.Range(0, count).Select(index => stem + (char)('a' + index)).ToArray();

    private static string[] Keys(IEnumerable<WordListViolation> violations) =>
        violations.Select(violation => violation.Key).Order(StringComparer.Ordinal).ToArray();

    [Fact(DisplayName =
        "Every registered list holds 10 to 13 words, except the grandfathered oversize lists (es, fr), because the ticket sets that size and the grandfathered list is held to its measured state.")]
    public void every_list_has_ten_to_thirteen_words()
    {
        // Arrange
        var registry = Real;

        // Act
        var violations = LanguageWordListRules.SizeViolations(registry);

        // Assert
        Keys(violations).Should().Equal(OversizeLists, LanguageWordListRules.Describe(violations));
    }

    [Fact(DisplayName =
        "Every entry is a non-empty, lowercase, single-token, Unicode-composed word and no list repeats a word, because the detector lowercases text, splits it on non-letters and drops one-letter tokens.")]
    public void every_entry_is_a_clean_single_token()
    {
        // Arrange
        var registry = Real;

        // Act
        var violations = LanguageWordListRules.FormatViolations(registry);

        // Assert
        violations.Should().BeEmpty(LanguageWordListRules.Describe(violations));
    }

    [Fact(DisplayName =
        "Every list has at least 2 words that no other list holds, except da and no, because 2 distinct words is the least that can win alone, and the two exceptions are held to their measured state.")]
    public void every_list_has_words_no_other_list_holds()
    {
        // Arrange
        var registry = Real;

        // Act
        var violations = LanguageWordListRules.UniqueWordViolations(registry);

        // Assert
        Keys(violations).Should().Equal(FewUniqueWordLists, LanguageWordListRules.Describe(violations));
    }

    [Fact(DisplayName =
        "No list is equal to, or inside, a sibling's list, because text in the contained language would score the sibling at least as many hits and could never win.")]
    public void no_list_is_a_subset_of_a_sibling()
    {
        // Arrange
        var registry = Real;

        // Act
        var violations = LanguageWordListRules.SubsetViolations(registry);

        // Assert
        violations.Should().BeEmpty(LanguageWordListRules.Describe(violations));
    }

    [Fact(DisplayName =
        "Every list has at least 2 words that each sibling lacks, except da against no and no against da, because the margin rule needs 2 distinct words and 2 more hits than the sibling; the two exceptions are held to their measured state.")]
    public void every_list_has_distinctive_words_against_every_sibling()
    {
        // Arrange
        var registry = Real;

        // Act
        var violations = LanguageWordListRules.DistinctiveViolations(registry);

        // Assert
        Keys(violations).Should().Equal(FewDistinctivePairs, LanguageWordListRules.Describe(violations));
    }

    [Fact(DisplayName =
        "A list flagged for native review shares at most 2 words with any other list, because new lists follow the siSwati precedent of words siblings do not use, and 2 shared words still leave at least 8 of 10 distinctive.")]
    public void flagged_lists_share_at_most_two_words_with_a_sibling()
    {
        // Arrange
        var registry = Real;
        var flagged = CatalogueLanguageWordListReviews.ByCode.Keys;

        // Act
        var violations = LanguageWordListRules.SharedWordViolations(registry, flagged);

        // Assert
        violations.Should().BeEmpty(LanguageWordListRules.Describe(violations));
    }

    [Fact(DisplayName =
        "The shared-word report names every registered language and lists each pair that shares a word, because a reviewer of a new list needs to see its overlap with the existing lists.")]
    public void overlap_report_covers_every_language_and_pair()
    {
        // Arrange
        var registry = Real;

        // Act
        var report = LanguageWordListAnalysis.OverlapReport();
        output.WriteLine(report);

        // Assert
        foreach (var code in registry.Keys)
        {
            report.Should().Contain($"{code}: {registry[code].Length} words");
        }

        var (a, b) = LanguageWordListAnalysis.OrderedPairs()
            .First(pair => string.CompareOrdinal(pair.A, pair.B) < 0
                           && LanguageWordListAnalysis.Shared(pair.A, pair.B).Length > 0
                           && !LanguageWordListRules.KnownFewUniqueWordLists.Contains(pair.A));
        report.Should().Contain($"{a} {b} {LanguageWordListAnalysis.Shared(a, b).Length}: ");
    }

    [Fact(DisplayName =
        "A list outside 10 to 13 words is reported, because the size bound must catch a list that is too short or too long.")]
    public void harness_catches_a_wrong_sized_list()
    {
        // Arrange
        var registry = Registry(("aa", Words("x", 9)), ("bb", Words("y", 14)), ("cc", Words("z", 10)));

        // Act
        var violations = LanguageWordListRules.SizeViolations(registry);

        // Assert
        Keys(violations).Should().Equal("aa", "bb");
    }

    [Fact(DisplayName =
        "Empty, whitespace, repeated, upper-case, multi-token, one-letter and decomposed-accent entries and a malformed language key are reported, because each can never match a token or shadows another entry.")]
    public void harness_catches_malformed_entries()
    {
        // Arrange
        var words = Words("x", 10);
        var registry = Registry(
            ("aa", [.. words, ""]),
            ("bb", [.. words, "   "]),
            ("cc", [.. words, words[0]]),
            ("dd", [.. words, "Upper"]),
            ("ee", [.. words, "two words"]),
            ("ff", [.. words, "a"]),
            ("gg", [.. words, "it's"]),
            ("hh", words),
            ("ii", [.. words, "cafe\u0301"]),
            ("Abcd", words));

        // Act
        var violations = LanguageWordListRules.FormatViolations(registry);

        // Assert
        Keys(violations).Distinct().Should().Equal("Abcd", "aa", "bb", "cc", "dd", "ee", "ff", "gg", "ii");
    }

    [Fact(DisplayName =
        "A list that sits inside a sibling's list is reported as a subset and as lacking distinctive words, because it can never beat that sibling.")]
    public void harness_catches_a_subset_list()
    {
        // Arrange
        var parent = Words("x", 12);
        var registry = Registry(("aa", parent), ("bb", parent[..10]));

        // Act
        var subset = LanguageWordListRules.SubsetViolations(registry);
        var distinctive = LanguageWordListRules.DistinctiveViolations(registry);

        // Assert
        Keys(subset).Should().Equal("bb>aa");
        Keys(distinctive).Should().Equal("bb>aa");
    }

    [Fact(DisplayName =
        "A list that shares all but one word with a sibling is reported as lacking distinctive and unique words, because one word cannot win the margin rule.")]
    public void harness_catches_a_list_with_one_distinctive_word()
    {
        // Arrange
        var shared = Words("x", 10);
        var registry = Registry(("aa", [.. shared, "yyyy"]), ("bb", [.. shared, "zzzz"]));

        // Act
        var distinctive = LanguageWordListRules.DistinctiveViolations(registry);
        var unique = LanguageWordListRules.UniqueWordViolations(registry);

        // Assert
        Keys(distinctive).Should().Equal("aa>bb", "bb>aa");
        Keys(unique).Should().Equal("aa", "bb");
    }

    [Fact(DisplayName =
        "A flagged list that shares 3 words with a sibling is reported and one that shares 2 is not, because 2 is the ceiling for new lists.")]
    public void harness_catches_a_flagged_list_sharing_too_many_words()
    {
        // Arrange
        var sibling = Words("x", 12);
        var registry = Registry(
            ("aa", [.. sibling[..3], .. Words("y", 9)]),
            ("bb", [.. sibling[..2], .. Words("z", 10)]),
            ("cc", sibling));

        // Act
        var violations = LanguageWordListRules.SharedWordViolations(registry, ["aa", "bb"]);

        // Assert
        Keys(violations).Should().Equal("aa>cc");
    }
}
