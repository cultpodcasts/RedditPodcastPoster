using FluentAssertions;
using RedditPodcastPoster.UrlSubmission.Languages;
using Xunit;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>
/// Danish (da) and Norwegian Bokmål (no) detection (#1815). The two lists were agent-authored on Jon's instruction
/// ("you have to do this") and have NOT been reviewed by a native speaker; a native review is welcome. The rule
/// the lists follow: a word that is spelled the same in both languages is in both lists or in neither, and every
/// other word is one that only one of the two languages uses, so shared words never tilt the result.
/// </summary>
public class CatalogueLanguageDanishNorwegianRules
{
    private readonly CatalogueLanguageDetector _detector = new();

    private string? Detect(string text) => _detector.Detect(LanguageWordListAnalysis.AsTexts(text)).Code;

    [Fact(DisplayName =
        "A natural Norwegian sentence names Norwegian (no), because its Norwegian-only function words (hadde, noe, litt) outscore the Danish list by more than 2 hits.")]
    public void norwegian_sentence_names_norwegian()
    {
        // Arrange
        const string text = "Jeg hadde ikke noe å gjøre, men det var litt kjedelig.";

        // Act
        var code = Detect(text);

        // Assert
        code.Should().Be("no");
    }

    [Fact(DisplayName =
        "A natural Danish sentence names Danish (da), because its Danish-only function words (havde, noget, lidt) outscore the Norwegian list by more than 2 hits.")]
    public void danish_sentence_names_danish()
    {
        // Arrange
        const string text = "Jeg havde ikke noget at lave, men det var lidt kedeligt.";

        // Act
        var code = Detect(text);

        // Assert
        code.Should().Be("da");
    }

    [Fact(DisplayName =
        "A second natural Norwegian sentence (hva, gjør, kanskje, noen, etter) names Norwegian, because none of those spellings is Danish.")]
    public void second_norwegian_sentence_names_norwegian()
    {
        // Arrange
        const string text = "Hva gjør du på mandag? Kanskje noen vil bli med oss etter jobben.";

        // Act
        var code = Detect(text);

        // Assert
        code.Should().Be("no");
    }

    [Fact(DisplayName =
        "A second natural Danish sentence (hvad, gør, måske, nogen, uden) names Danish, because none of those spellings is Norwegian.")]
    public void second_danish_sentence_names_danish()
    {
        // Arrange
        const string text = "Hvad gør du på mandag? Måske vil nogen med os, uden at børnene ved det.";

        // Act
        var code = Detect(text);

        // Assert
        code.Should().Be("da");
    }

    [Fact(DisplayName =
        "Text made of every word of the Norwegian list names Norwegian and of the Danish list names Danish, because each list holds more own words than the two share.")]
    public void each_lists_own_words_name_their_language()
    {
        // Arrange
        var norwegian = string.Join(' ', LanguageWordListAnalysis.Registry["no"]);
        var danish = string.Join(' ', LanguageWordListAnalysis.Registry["da"]);

        // Act
        var named = (No: Detect(norwegian), Da: Detect(danish));

        // Assert
        named.Should().Be(("no", "da"));
    }

    [Fact(DisplayName =
        "Text made only of words spelled the same in Danish and Norwegian returns no language, because both lists score the same hits.")]
    public void shared_danish_norwegian_words_name_no_language()
    {
        // Arrange
        const string text = "og ikke på til og ikke på til og ikke";

        // Act
        var code = Detect(text);

        // Assert
        code.Should().BeNull();
    }

    [Fact(DisplayName =
        "Danish and Norwegian words in equal measure return no language, because the margin rule needs 2 more hits than the runner-up.")]
    public void balanced_danish_and_norwegian_words_name_no_language()
    {
        // Arrange
        const string text = "hva hvad noe noget noen nogen";

        // Act
        var code = Detect(text);

        // Assert
        code.Should().BeNull();
    }

    [Fact(DisplayName =
        "A Norwegian sentence with one stray Danish word still names Norwegian, because one Danish hit does not close the 2-hit margin.")]
    public void one_stray_danish_word_does_not_flip_norwegian()
    {
        // Arrange
        const string text = "Hva gjør du, kanskje noen vil litt hjelp, men måske ikke.";

        // Act
        var code = Detect(text);

        // Assert
        code.Should().Be("no");
    }

    [Fact(DisplayName =
        "Every word spelled the same in Danish and Norwegian and listed for one of them is listed for both, because a shared word held by one list only would tilt Norwegian or Danish text to the other language.")]
    public void shared_spellings_are_never_held_by_one_list_only()
    {
        // Arrange
        // Words the author knows both languages use with this spelling and that other lists might tempt one list to hold.
        string[] sameInBoth = ["og", "at", "en", "ikke", "på", "til", "det", "som", "for", "med", "den", "har"];
        var da = LanguageWordListAnalysis.Registry["da"];
        var no = LanguageWordListAnalysis.Registry["no"];

        // Act
        var oneSided = sameInBoth.Where(word => da.Contains(word) != no.Contains(word)).ToArray();

        // Assert
        oneSided.Should().BeEmpty();
    }

    [Theory(DisplayName =
        "Swedish, German, English, Dutch and Icelandic sentences do not name Danish or Norwegian, because the da and no words are spellings those languages do not share.")]
    [InlineData("Vi pratar om det som har hänt och vad det betyder för oss. Det är inte lätt att veta till vilken nytta det gjordes, men det gick bra efter en stund av mycket arbete.")]
    [InlineData("Das ist nicht der Grund, warum wir mit dem Auto auf den Berg fahren und die Kinder von der Schule abholen.")]
    [InlineData("We talked about what he had at the time and that he did not know for sure what was on the table at all.")]
    [InlineData("Het is niet een van de dingen die we voor het eerst zien, maar het is ook een goed begin naar de zomer.")]
    [InlineData("Þetta er ekki það sem við sögðum og við förum til Akureyrar fyrir helgina en ekki lengur.")]
    public void other_languages_do_not_become_danish_or_norwegian(string text)
    {
        // Arrange
        // Act
        var code = Detect(text);

        // Assert
        code.Should().NotBe("da").And.NotBe("no");
    }
}
