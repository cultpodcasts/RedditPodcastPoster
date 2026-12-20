using FluentAssertions;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Languages;
using RedditPodcastPoster.UrlSubmission.Models;
using Xunit;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>
/// #1926: a podcast created from a YouTube video takes the language YouTube declares for the video
/// (defaultAudioLanguage) when text detection has no winner. Detection still wins when it has one, English
/// stays null, and an unusable declaration is never guessed at.
/// </summary>
public class YouTubeDeclaredLanguageRules
{
    private const string Spanish = "el programa de la noche con una historia para todos";

    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    public YouTubeDeclaredLanguageRules() =>
        _mocker.Use<ICatalogueLanguageDetector>(new CatalogueLanguageDetector());

    private CategorisedItem YouTubeItem(string? declared, string? title = null) =>
        new(null, null, null, null, null,
            new CategorisedYouTubeItem(
                _fixture.CreateYouTubeId(),
                _fixture.CreateYouTubeId(),
                _fixture.CreateTitle(),
                string.Empty,
                string.Empty,
                title ?? _fixture.CreateTitle(),
                string.Empty,
                DomainTestFixture.UtcDaysAgo(1),
                _fixture.CreateDuration(),
                null,
                false,
                null,
                null) { DefaultAudioLanguage = declared },
            null,
            Service.YouTube);

    private static SubmitOptions Options(params string[] supported) =>
        new(null, true, EnforceLanguageGate: true, SupportedLanguageCodes: supported);

    private Task<CatalogueLanguageAdmission> NewPodcastAdmission(CategorisedItem item, SubmitOptions options) =>
        _mocker.CreateInstance<CatalogueLanguageGate>().Evaluate(
            CatalogueLanguageTextReader.FromCategorisedItem(item, null), true, options);

    [Fact(DisplayName =
        "A new podcast from a YouTube video that declares Dutch audio gets Dutch as its default language even when its title and description are too short or mixed for text detection.")]
    public async Task declared_dutch_is_stored_when_detection_has_no_winner()
    {
        // Arrange
        var item = YouTubeItem("nl");

        // Act
        var admission = await NewPodcastAdmission(item, Options("nl"));

        // Assert
        admission.Hold.Should().BeFalse();
        admission.LanguageCode.Should().Be("nl");
        admission.SetsDefaultLanguage.Should().BeTrue();
    }

    [Fact(DisplayName =
        "A regional YouTube audio-language tag such as nl-NL is stored as its neutral language, the same as the plain code.")]
    public async Task regional_declared_tag_is_stored_as_the_neutral_language()
    {
        // Arrange
        var item = YouTubeItem("nl-NL");

        // Act
        var admission = await NewPodcastAdmission(item, Options("nl"));

        // Assert
        admission.LanguageCode.Should().Be("nl");
    }

    [Fact(DisplayName =
        "A declared language that is not yet supported holds for the language prompt like a detected one, so the curator decides before anything is written.")]
    public async Task declared_unsupported_language_prompts_like_a_detected_one()
    {
        // Arrange
        var item = YouTubeItem("nl");

        // Act
        var admission = await NewPodcastAdmission(item, Options("es"));

        // Assert
        admission.Hold.Should().BeTrue();
        admission.Prompt!.Code.Should().Be("nl");
        admission.Prompt.Signals.Should().NotBeEmpty();
    }

    [Theory(DisplayName =
        "An English declaration, no declaration, or one that is not a language code leaves the new podcast without a default language: English stays null and nothing is guessed.")]
    [InlineData("en")]
    [InlineData("en-GB")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("und")]
    [InlineData("zxx")]
    [InlineData("not-a-language")]
    [InlineData("-nl")]
    public async Task English_missing_or_unusable_declaration_sets_no_language(string? declared)
    {
        // Arrange
        var item = YouTubeItem(declared);

        // Act
        var admission = await NewPodcastAdmission(item, Options("nl", "es"));

        // Assert
        admission.Hold.Should().BeFalse();
        admission.LanguageCode.Should().BeNull();
        admission.SetsDefaultLanguage.Should().BeFalse();
    }

    [Fact(DisplayName =
        "When text detection has a confident winner it is used, not the YouTube declaration, so the declaration only fills a gap and never overrides what the text shows.")]
    public async Task confident_detection_wins_over_the_declaration()
    {
        // Arrange
        var item = YouTubeItem("nl", Spanish);

        // Act
        var admission = await NewPodcastAdmission(item, Options("nl", "es"));

        // Assert
        admission.LanguageCode.Should().Be("es");
    }

    [Fact(DisplayName =
        "The declared audio language is carried from the resolved YouTube item into the language texts the gate reads, and only for the YouTube authority.")]
    public void declared_language_is_read_from_the_youtube_item_only()
    {
        // Arrange
        var item = YouTubeItem("nl");

        // Act
        var texts = CatalogueLanguageTextReader.FromCategorisedItem(item, null);
        var other = CatalogueLanguageTextReader.FromCategorisedItem(item with { Authority = Service.Spotify }, null);

        // Assert
        texts.DeclaredLanguage.Should().Be("nl");
        other.DeclaredLanguage.Should().BeNull();
    }

    [Fact(DisplayName =
        "A YouTube language declaration never prompts or changes anything when the video is added to an existing podcast, because only a new podcast takes a default from the video.")]
    public async Task declaration_is_ignored_for_an_existing_podcast()
    {
        // Arrange
        var item = YouTubeItem("nl");

        // Act
        var admission = await _mocker.CreateInstance<CatalogueLanguageGate>().Evaluate(
            CatalogueLanguageTextReader.FromCategorisedItem(item, null), false, Options("es"));

        // Assert
        admission.Hold.Should().BeFalse();
        admission.LanguageCode.Should().BeNull();
    }
}
