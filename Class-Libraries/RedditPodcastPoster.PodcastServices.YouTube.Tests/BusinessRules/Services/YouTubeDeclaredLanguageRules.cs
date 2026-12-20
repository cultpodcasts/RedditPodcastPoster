using FluentAssertions;
using Google.Apis.YouTube.v3.Data;
using RedditPodcastPoster.PodcastServices.YouTube.Services;
using Xunit;

namespace RedditPodcastPoster.PodcastServices.YouTube.Tests.BusinessRules.Services;

/// <summary>#1926: the language a resolved YouTube video declares, used as a signal for a new podcast's default language.</summary>
public class YouTubeDeclaredLanguageRules
{
    [Fact(DisplayName =
        "When a video declares both an audio language and a metadata language, the audio language is the declared language, because it states what is spoken.")]
    public void audio_language_wins_over_metadata_language()
    {
        // Arrange
        var snippet = new VideoSnippet { DefaultAudioLanguage = "nl", DefaultLanguage = "de" };

        // Act
        var declared = YouTubeUrlCategoriser.DeclaredLanguage(snippet);

        // Assert
        declared.Should().Be("nl");
    }

    [Fact(DisplayName =
        "When a video declares only a metadata language, that is the declared language.")]
    public void metadata_language_is_used_when_no_audio_language()
    {
        // Arrange
        var snippet = new VideoSnippet { DefaultLanguage = "nl-NL" };

        // Act
        var declared = YouTubeUrlCategoriser.DeclaredLanguage(snippet);

        // Assert
        declared.Should().Be("nl-NL");
    }

    [Fact(DisplayName =
        "When a video declares neither language, nothing is declared, so no language is guessed.")]
    public void no_declaration_is_null()
    {
        // Arrange
        var snippet = new VideoSnippet();

        // Act
        var declared = YouTubeUrlCategoriser.DeclaredLanguage(snippet);

        // Assert
        declared.Should().BeNull();
    }
}
