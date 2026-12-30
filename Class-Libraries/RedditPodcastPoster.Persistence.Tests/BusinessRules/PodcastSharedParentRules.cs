using System.Text.Json;
using FluentAssertions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.Persistence.Tests.BusinessRules;

/// <summary>ADR 0008 S0a: the shared podcast parent changes no stored document.</summary>
public class PodcastSharedParentRules
{
    /// <summary>The stored member names and their order, as they were before the shared parent.</summary>
    private const string StoredMembers =
        "_ts id type name description latestReleased lang lastIndexed removed indexRemoved publisher " +
        "hasBundledEpisodes indexAllEpisodes ignoreAllEpisodes bypassShortEpisodeChecking minimumDuration " +
        "alwaysPromoteAsHero carriesFilms declinedFilmIds releaseAuthority primaryPostService mergedInto " +
        "spotifyId spotifyMarket spotifyEpisodesQueryIsExpensive spotifyEpisodeCount appleId appleEpisodeCount " +
        "bbcSoundsBrandPid youTubeChannelId additionalYouTubeChannels youTubePlaylistId youTubePlaylistIdHistory " +
        "youTubePlaylistOwnerChannelId youTubePlaylistOrder youTubePublicationOffset " +
        "youTubePlaylistQueryIsExpensive youTubeChannelSearchForbidden youTubeIndexingHints " +
        "skipEnrichingFromYouTube youTubeNotificationSubscriptionLeaseExpiry twitterHandle blueskyHandle " +
        "hashtag enrichmentHashTags titleRegex descriptionRegex episodeMatchRegex episodeIncludeTitleRegex " +
        "ignoredAssociatedSubjects ignoredSubjects defaultSubject searchTerms knownTerms fileKey";

    private readonly DomainTestFixture _fixture = new();

    [Fact(DisplayName =
        "A stored podcast keeps every member under the same JSON name and in the same order when its members live on a shared parent.")]
    public void Stored_podcast_document_shape_is_unchanged()
    {
        // Arrange
        var podcast = new Podcast
        {
            IndexRemoved = true,
            CarriesFilms = true,
            DeclinedFilmIds = [_fixture.CreateGuid()],
            MergedInto = _fixture.CreateGuid(),
            BbcSoundsBrandPid = _fixture.Create<string>(),
            AdditionalYouTubeChannels = [new AdditionalYouTubeChannel { YouTubeChannelId = _fixture.CreateYouTubeChannelId() }],
            YouTubePlaylistOwnerChannelId = _fixture.CreateYouTubeChannelId(),
            YouTubeIndexingHints = new YouTubeIndexingHints()
        };

        // Act
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(podcast));
        var names = document.RootElement.EnumerateObject().Select(x => x.Name);

        // Assert
        names.Should().Equal(StoredMembers.Split(' '));
    }

    [Fact(DisplayName =
        "The shared podcast parent is abstract and declares no Cosmos type, so only a concrete kind is ever stored.")]
    public void Shared_parent_is_never_a_stored_kind()
    {
        // Arrange
        var parent = typeof(Podcast).BaseType!;

        // Act
        var declaredSelectors = parent.GetCustomAttributes(typeof(CosmosSelectorAttribute), inherit: false);

        // Assert
        parent.Should().Be(typeof(PodcastBase));
        parent.IsAbstract.Should().BeTrue();
        declaredSelectors.Should().BeEmpty();
    }
}
