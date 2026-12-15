using FluentAssertions;
using RedditPodcastPoster.UrlSubmission.Languages;
using Xunit;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>
/// Confusion scaffolding for every registered language pair (#1797): text made only of one language's words may
/// name that language or no language, never a sibling. Reusable as lists are added: the pairs come from the registry.
/// </summary>
public class CatalogueLanguageConfusionRules
{
    private readonly CatalogueLanguageDetector _detector = new();

    // Lists whose own words cannot name them (see the registry rules). Held to their measured state.
    // KNOWN: likely defect, reported in #1797 and not changed by the harness.
    private static readonly string[] ListsWithoutEnoughUniqueWords = ["da", "no"];

    private string? Detect(string text) => _detector.Detect(LanguageWordListAnalysis.AsTexts(text)).Code;

    [Fact(DisplayName =
        "Text made only of language A's words never names a sibling B, for every ordered pair of registered languages and every sample shape, because A's words score A at least as many hits as any other list and the margin rule needs 2 more.")]
    public void a_text_never_names_a_sibling()
    {
        // Arrange
        var confusions = new List<string>();

        // Act
        foreach (var (a, b) in LanguageWordListAnalysis.OrderedPairs())
        {
            foreach (var (shape, text) in LanguageWordListAnalysis.SentencesFrom(a, b))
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
        foreach (var code in LanguageWordListAnalysis.Codes.Where(code => !ListsWithoutEnoughUniqueWords.Contains(code)))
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
        // KNOWN: likely defect, reported in #1797 and not changed by the harness.
        var norwegian = string.Join(' ', LanguageWordListAnalysis.Registry["no"]);

        // Act
        var code = Detect(norwegian);

        // Assert
        code.Should().BeNull();
    }
}
