using FluentAssertions;
using RedditPodcastPoster.UrlSubmission.Languages;
using Xunit;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>
/// nr, st, tn, ts, ve and nso are detected from words the neighbouring languages hardly use (#1797). The texts here
/// are synthetic runs of list words, not sentences: nobody on the team reads these languages.
/// </summary>
public class CatalogueLanguageSouthernAfricanRules
{
    private readonly CatalogueLanguageDetector _detector = new();

    [Theory(DisplayName =
        "A title and description holding a language's own function words name that language (#1797).")]
    [InlineData("nr", "begodu bonyana nanyana nofana")]
    [InlineData("st", "ho ea oa hore")]
    [InlineData("tn", "jwa fa jaaka kgotsa")]
    [InlineData("ts", "leswi leyi naswona leswaku")]
    [InlineData("ve", "vha kha uri zwa")]
    [InlineData("nso", "tša tše bja gomme")]
    public void own_words_name_the_language(string code, string words)
    {
        // Arrange
        var texts = Texts(words, words);

        // Act
        var detection = _detector.Detect(texts);

        // Assert
        detection.Code.Should().Be(code);
    }

    [Theory(DisplayName =
        "Particles the Sotho-Tswana or Nguni languages share never name one of these six languages, because a shared " +
        "word cannot tell them apart (#1797).")]
    [InlineData("le ya ka ba sa tsa la wa se ke bo di batho")]
    [InlineData("kanye khona lapho abantu ukuthi kodwa futhi ngoba noma njengoba")]
    public void shared_particles_name_none_of_them(string words)
    {
        // Arrange
        var texts = Texts(words, words);

        // Act
        var detection = _detector.Detect(texts);

        // Assert
        new[] { "nr", "st", "tn", "ts", "ve", "nso" }.Should().NotContain(detection.Code);
    }

    private static CatalogueLanguageTexts Texts(string title, string description) =>
        CatalogueLanguageTexts.From(
            parentTitle: null,
            parentDescription: null,
            childTitle: title,
            childDescription: description,
            parentNoun: "Podcast",
            childNoun: "Episode");
}
