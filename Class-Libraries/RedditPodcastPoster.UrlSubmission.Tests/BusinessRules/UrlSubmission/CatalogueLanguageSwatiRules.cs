using FluentAssertions;
using RedditPodcastPoster.UrlSubmission.Languages;
using Xunit;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>
/// siSwati (ss) is detected from words that are not shared with the related Nguni and Sotho languages,
/// so Zulu and Xhosa text never reads as siSwati. The word list needs a siSwati reader's review.
/// </summary>
public class CatalogueLanguageSwatiRules
{
    private readonly CatalogueLanguageDetector _detector = new();

    private static CatalogueLanguageTexts Texts(string title, string description) =>
        CatalogueLanguageTexts.From(
            parentTitle: null,
            parentDescription: null,
            childTitle: title,
            childDescription: description,
            parentNoun: "Podcast",
            childNoun: "Episode");

    [Fact(DisplayName =
        "When a title and description use siSwati function words, detection names siSwati with code ss, because those words are distinctive to siSwati.")]
    public void swati_sentence_names_ss()
    {
        // Arrange
        var texts = Texts(
            "Tintfo tebantfu futsi sikhatsi",
            "Lesi sikhatsi sekutsi bantfu bativa kutsi tinsuku tintfo kwetfu futsi kodvwa ngenca yekutsi");

        // Act
        var detection = _detector.Detect(texts);

        // Assert
        detection.Code.Should().Be("ss");
        detection.EnglishName.Should().Be("siSwati");
    }

    [Fact(DisplayName =
        "When text is Zulu, detection does not name siSwati, because the siSwati word list holds only words Zulu does not use.")]
    public void zulu_sentence_is_not_swati()
    {
        // Arrange
        var texts = Texts(
            "Abantu abaningi futhi kodwa",
            "Ngoba noma kanye njengoba abantu bathi ukuthi isikhathi sethu siyashintsha kodwa futhi izinto zethu zihlala zinjalo");

        // Act
        var detection = _detector.Detect(texts);

        // Assert
        detection.Code.Should().NotBe("ss");
    }

    [Fact(DisplayName =
        "When Nguni text shares several words with siSwati (ngoba, njengoba, noma, kanye), detection does not name siSwati, because those shared words are kept out of the siSwati list; adding one to it would turn this red.")]
    public void nguni_text_with_shared_words_is_not_swati()
    {
        // Arrange: four distinct shared words, so a list that held them would reach 4 hits and 4 distinct words,
        // clearing the detector's margin rule (3 hits, 2 distinct words, runner-up + 2) with no rival language.
        var texts = Texts(
            "Abantu abaninzi ngoba kodwa",
            "Ngoba abantu bathi njengoba ixesha lethu liyatshintsha kodwa noma kanye nabo izinto zihlala zinjalo");

        // Act
        var detection = _detector.Detect(texts);

        // Assert
        detection.Code.Should().NotBe("ss");
    }

    [Fact(DisplayName =
        "When text is Sesotho, detection does not name siSwati, because Sesotho uses none of the siSwati words.")]
    public void sesotho_sentence_is_not_swati()
    {
        // Arrange
        var texts = Texts(
            "Batho ba bangata le hona",
            "Empa hobane batho ba re nako ea rona e a fetoha empa le hona dintho tsa rona di dula di le jwalo");

        // Act
        var detection = _detector.Detect(texts);

        // Assert
        detection.Code.Should().NotBe("ss");
    }

    [Fact(DisplayName =
        "When a single siSwati word appears, detection returns no language, because the margin rule needs at least two distinct words.")]
    public void single_swati_word_is_not_enough()
    {
        // Arrange
        var texts = Texts("Futsi", "Futsi futsi futsi");

        // Act
        var detection = _detector.Detect(texts);

        // Assert
        detection.Code.Should().BeNull();
    }

    [Fact(DisplayName =
        "No siSwati word appears in another language's word list, and none of the Nguni words siSwati shares with Zulu and Xhosa is in the list, because a shared word would let related languages read as siSwati.")]
    public void swati_words_are_distinctive()
    {
        // Arrange
        var swati = CatalogueLanguageDetector.LatinWords["ss"];
        var sharedWithNguni = new[] { "ngoba", "noma", "kanye", "njengoba", "lapho" };

        // Act
        var inOtherLists = CatalogueLanguageDetector.LatinWords
            .Where(pair => pair.Key != "ss")
            .SelectMany(pair => pair.Value)
            .Intersect(swati)
            .ToArray();

        // Assert
        inOtherLists.Should().BeEmpty();
        swati.Should().NotIntersectWith(sharedWithNguni);
    }
}
