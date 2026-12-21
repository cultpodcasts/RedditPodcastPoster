using FluentAssertions;
using RedditPodcastPoster.UrlSubmission.Languages;
using Xunit;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>
/// Evidence scoring and false-positive tuning for the language re-detect report (#1972). Fixtures are short synthetic
/// sentences, never stored episode text. The detector itself is unchanged: scoring only grades what it names.
/// </summary>
public class CatalogueLanguageEvidenceRules
{
    private readonly CatalogueLanguageDetector _detector = new();

    private static CatalogueLanguageTexts Texts(string title, string description) =>
        CatalogueLanguageTexts.From(null, null, title, description, "Podcast", "Episode");

    private (string? Code, CatalogueLanguageEvidence Evidence) Graded(string title, string description)
    {
        var texts = Texts(title, description);
        var code = _detector.Detect(texts).Code;
        return (code, CatalogueLanguageEvidenceScorer.Score(texts, code));
    }

    [Fact(DisplayName =
        "English text that matches Portuguese on do, com and as scores as weak Portuguese evidence, because 1-2 letter words carry no weight and one distinct weighted word is not enough.")]
    public void english_with_do_com_as_is_weak_portuguese()
    {
        // Arrange
        var texts = Texts("We do the show", "Visit example com and read as we go; do join us as always");

        // Act
        var evidence = CatalogueLanguageEvidenceScorer.Score(texts, "pt");

        // Assert
        evidence.Strength.Should().Be(LanguageEvidenceStrength.Weak);
        evidence.WeightedWords.Should().BeLessThan(2);
    }

    [Fact(DisplayName =
        "Words of one or two letters carry no weight, because they match in every language.")]
    public void two_letter_words_carry_no_weight()
    {
        // Arrange
        var texts = Texts("de la en", "de la en el de");

        // Act
        var evidence = CatalogueLanguageEvidenceScorer.Score(texts, "es");

        // Assert
        evidence.WeightedWords.Should().Be(0);
        evidence.Strength.Should().Be(LanguageEvidenceStrength.Weak);
    }

    [Fact(DisplayName =
        "A word listed for more than one language carries half weight, so Spanish text scored as Portuguese on shared words is weak.")]
    public void shared_words_carry_half_weight()
    {
        // Arrange: para and que are in the Spanish, Portuguese and French lists.
        var texts = Texts("Hola", "para que sirve esto");

        // Act
        var evidence = CatalogueLanguageEvidenceScorer.Score(texts, "pt");

        // Assert
        evidence.Score.Should().Be(1);
        evidence.Strength.Should().Be(LanguageEvidenceStrength.Weak);
    }

    [Fact(DisplayName =
        "Several distinct unshared words in a description make strong evidence, because distinct words are what separate a language from chance.")]
    public void many_distinct_words_make_strong_evidence()
    {
        // Act
        var (code, evidence) = Graded(
            "Resumen",
            "Hoy hablamos de una historia que sucedió para los vecinos con esta gente, como este grupo del barrio por las noches");

        // Assert
        code.Should().Be("es");
        evidence.Strength.Should().Be(LanguageEvidenceStrength.Strong);
        evidence.WeightedWords.Should().BeGreaterThanOrEqualTo(4);
    }

    [Fact(DisplayName =
        "A weighted word in the title adds to the score, because a title in the language is stronger than a description match alone.")]
    public void title_match_adds_to_score()
    {
        // Arrange
        var withoutTitle = CatalogueLanguageEvidenceScorer.Score(Texts("Hola", "das ist nicht gut mit dem Plan"), "de");
        var withTitle = CatalogueLanguageEvidenceScorer.Score(Texts("Das ist nicht", "gut mit dem Plan"), "de");

        // Assert
        withTitle.TitleMatch.Should().BeTrue();
        withoutTitle.TitleMatch.Should().BeFalse();
        withTitle.Score.Should().BeGreaterThan(withoutTitle.Score);
    }

    [Fact(DisplayName =
        "A script detection or a language with no function-word list is not scored down, because there are no function words to weigh.")]
    public void script_or_unlisted_language_is_strong()
    {
        // Arrange
        var texts = Texts("x", "y");

        // Act
        var evidence = CatalogueLanguageEvidenceScorer.Score(texts, "ko");

        // Assert
        evidence.WordBased.Should().BeFalse();
        evidence.Strength.Should().Be(LanguageEvidenceStrength.Strong);
    }

    [Theory(DisplayName =
        "Style rows for Agora Quantica BCN (es), BILD Promis and AFP Deutsch (de), AFP and BLAST (fr) and Soli (it) still detect their language with strong evidence, because tuning must not lose real foreign-language podcasts.")]
    [InlineData("es", "Coloquios sobre el tema", "Hoy hablamos de la historia que vivieron los vecinos con una familia para el grupo por las tardes como este caso del barrio")]
    [InlineData("de", "Das sagte der Zeuge", "Der Bericht ist nicht ein Beweis und die Familie von dem Mann geht mit den Kindern auf den Weg, das ist eine Geschichte")]
    [InlineData("fr", "Les enfants dans la rue", "Nous parlons des enfants avec les familles pour que le récit soit une histoire qui est dans la ville et pas sur la place")]
    [InlineData("it", "Una storia nuova", "Questo racconto che sono la parte della storia non è per il gruppo con una donna del paese e della famiglia")]
    public void real_foreign_rows_still_detect_with_strong_evidence(string expected, string title, string description)
    {
        // Arrange
        var expectedCode = expected;

        // Act
        var (code, evidence) = Graded(title, description);

        // Assert
        code.Should().Be(expectedCode);
        evidence.Strength.Should().Be(LanguageEvidenceStrength.Strong);
    }

    [Fact(DisplayName =
        "The detector still ignores a title or description with too little evidence, because scoring must not change what Detect returns.")]
    public void detect_is_unchanged_for_thin_text()
    {
        // Arrange
        var texts = Texts("We do", "Read it");

        // Act
        var detection = _detector.Detect(texts);

        // Assert
        detection.Code.Should().BeNull();
    }
}
