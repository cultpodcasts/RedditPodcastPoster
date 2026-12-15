using FluentAssertions;
using RedditPodcastPoster.UrlSubmission.Languages;
using Xunit;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>
/// Confusion scaffolding over the registry (#1797). The word-data guards are the unique-word and shared-word tests
/// here and the registry rules; the first test only guards the detector's margin logic. Pairs and languages come
/// from the registry, so a new list is covered with no test edits.
/// </summary>
public class CatalogueLanguageConfusionRules
{
    private readonly CatalogueLanguageDetector _detector = new();

    private string? Detect(string text) => _detector.Detect(LanguageWordListAnalysis.AsTexts(text)).Code;

    [Fact(DisplayName =
        "Text made only of one language's own words names that language or no language, for every registered language, because no list can score more hits than the language the words come from and the margin rule needs 2 more; this guards the detector's margin logic, not the word data.")]
    public void a_languages_own_words_never_name_another_language()
    {
        // Arrange
        var confusions = new List<string>();

        // Act
        foreach (var a in LanguageWordListAnalysis.Codes)
        {
            foreach (var (shape, text) in LanguageWordListAnalysis.SentencesFrom(a))
            {
                var code = Detect(text);
                if (code != null && code != a)
                {
                    confusions.Add($"{a} text ({shape}) named {code}: {text}");
                }
            }
        }

        // Assert
        confusions.Should().BeEmpty(string.Join(Environment.NewLine, confusions));
    }

    [Fact(DisplayName =
        "Text made only of words that two lists share returns no language, for every pair that shares a word, because both lists score the same hits and the margin rule needs 2 more.")]
    public void shared_words_alone_are_ambiguous()
    {
        // Arrange
        var wrong = new List<string>();

        // Act
        foreach (var (a, b) in LanguageWordListAnalysis.OrderedPairs()
                     .Where(pair => LanguageWordListAnalysis.Shared(pair.A, pair.B).Length > 0))
        {
            var code = Detect(LanguageWordListAnalysis.SharedOnlyText(a, b));
            if (code != null)
            {
                wrong.Add($"{a}/{b} shared words named {code}");
            }
        }

        // Assert
        wrong.Should().BeEmpty(string.Join(Environment.NewLine, wrong));
    }

    [Fact(DisplayName =
        "Text made of a language's own unique words, each twice, names that language, for every language with 2 or more unique words except English, because no sibling scores a hit; English returns no language by design.")]
    public void unique_words_name_their_language()
    {
        // Arrange
        var wrong = new List<string>();

        // Act
        foreach (var code in LanguageWordListAnalysis.Codes.Where(code => !LanguageWordListRules.KnownFewUniqueWordLists.Contains(code)))
        {
            var unique = LanguageWordListAnalysis.UniqueToLanguage(code);
            var expected = code == LanguageWordListAnalysis.EnglishCode ? null : code;
            var named = Detect(string.Join(' ', unique.Concat(unique)));
            if (named != expected)
            {
                wrong.Add($"{code} unique words named {named ?? "no language"}, expected {expected ?? "no language"}");
            }
        }

        // Assert
        wrong.Should().BeEmpty(string.Join(Environment.NewLine, wrong));
    }

    [Fact(DisplayName =
        "The Danish and Norwegian lists cannot name their language from all of their own words, because they share ten of eleven words; this pins the measured state of that existing overlap.")]
    public void danish_and_norwegian_lists_remain_ambiguous()
    {
        // Arrange
        // KNOWN defect, see #1815; not changed by the harness.
        var norwegian = string.Join(' ', LanguageWordListAnalysis.Registry["no"]);

        // Act
        var code = Detect(norwegian);

        // Assert
        code.Should().BeNull();
    }
}
