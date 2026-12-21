using FluentAssertions;
using Moq;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.Tests.Support;

namespace RedditPodcastPoster.PodcastServices.Tests.BusinessRules.Indexing;

/// <summary>
/// Policy (Jon, 18 Dec 2026; narrowed to YouTube-sourced episodes 19 Dec 2026, #1910): an episode whose YouTube title
/// carries the 📱 mobile-version indicator is never indexed. The rule sits in <see cref="Catalogue.Episodes.EpisodeProvider"/>
/// so every index and discovery path for a parent is covered, and applies only to an episode with a YouTube id/url.
/// </summary>
public class MobileVersionTitleRules
{
    private const string Phone = "\U0001F4F1";
    private readonly DomainTestFixture _fixture = new();

    [Fact(DisplayName =
        "An episode whose YouTube title carries the 📱 mobile-version indicator is not indexed, " +
        "even when no plain-titled twin exists.")]
    public async Task mobile_version_title_is_not_indexed_without_a_plain_twin()
    {
        // Arrange
        var harness = new EpisodeProviderTestHarness();
        var sut = harness.CreateSut();
        var podcast = _fixture.CreateYouTubeReleaseAuthorityPodcastWithNegativeDelay();
        var context = new IndexingContext { SkipSpotifyUrlResolving = true };
        var mobile = _fixture.CreateYouTubeCatalogueEpisode(b => b.WithTitle($"The Right Wing War on Christmas {Phone}"));
        harness.YouTubeHandler
            .Setup(x => x.GetEpisodes(podcast, It.IsAny<IEnumerable<Episode>>(), context))
            .ReturnsAsync(new EpisodeRetrievalHandlerResponse([mobile], Handled: true));

        // Act
        var discovered = await sut.GetEpisodes(podcast, [], context);

        // Assert
        discovered.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "An episode whose YouTube title carries the 📱 indicator with an emoji variation selector (U+FE0F) " +
        "is treated as a mobile version and is not indexed.")]
    public async Task mobile_version_title_with_variation_selector_is_not_indexed()
    {
        // Arrange
        var harness = new EpisodeProviderTestHarness();
        var sut = harness.CreateSut();
        var podcast = _fixture.CreateYouTubeReleaseAuthorityPodcastWithNegativeDelay();
        var context = new IndexingContext { SkipSpotifyUrlResolving = true };
        var mobile = _fixture.CreateYouTubeCatalogueEpisode(b => b.WithTitle($"Some episode {Phone}\uFE0F"));
        harness.YouTubeHandler
            .Setup(x => x.GetEpisodes(podcast, It.IsAny<IEnumerable<Episode>>(), context))
            .ReturnsAsync(new EpisodeRetrievalHandlerResponse([mobile], Handled: true));

        // Act
        var discovered = await sut.GetEpisodes(podcast, [], context);

        // Assert
        discovered.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A 📱 mobile-version upload and its plain twin of the same release: only the plain upload is indexed.")]
    public async Task only_the_plain_twin_of_a_mobile_version_upload_is_indexed()
    {
        // Arrange
        var harness = new EpisodeProviderTestHarness();
        var sut = harness.CreateSut();
        var podcast = _fixture.CreateYouTubeReleaseAuthorityPodcastWithNegativeDelay();
        var context = new IndexingContext { SkipSpotifyUrlResolving = true };
        var plain = _fixture.CreateYouTubeCatalogueEpisode(b => b.WithTitle("The Right Wing War on Christmas"));
        var mobile = _fixture.CreateYouTubeCatalogueEpisode(b => b.WithTitle($"The Right Wing War on Christmas {Phone}"));
        harness.YouTubeHandler
            .Setup(x => x.GetEpisodes(podcast, It.IsAny<IEnumerable<Episode>>(), context))
            .ReturnsAsync(new EpisodeRetrievalHandlerResponse([plain, mobile], Handled: true));

        // Act
        var discovered = await sut.GetEpisodes(podcast, [], context);

        // Assert
        discovered.Should().ContainSingle().Which.Should().BeSameAs(plain);
    }

    [Fact(DisplayName =
        "A 📱 title on a Spotify-sourced episode (no YouTube id or url) is indexed as normal: the mobile-version rule is YouTube-only.")]
    public async Task mobile_version_title_from_spotify_is_indexed()
    {
        // Arrange
        var harness = new EpisodeProviderTestHarness();
        var sut = harness.CreateSut();
        var podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        var context = new IndexingContext { SkipYouTubeUrlResolving = true };
        var mobile = _fixture.CreateSpotifyCatalogueEpisode(b => b.WithTitle($"Episode {Phone}"));
        var plain = _fixture.CreateSpotifyCatalogueEpisode(b => b.WithTitle("Episode"));
        harness.SpotifyHandler
            .Setup(x => x.GetEpisodes(podcast, context))
            .ReturnsAsync(new EpisodeRetrievalHandlerResponse([mobile, plain], Handled: true));

        // Act
        var discovered = await sut.GetEpisodes(podcast, [], context);

        // Assert
        discovered.Should().HaveCount(2).And.Contain(mobile);
    }

    [Fact(DisplayName =
        "A 📱 title on an Apple-sourced episode (no YouTube id or url) is indexed as normal: the mobile-version rule is YouTube-only.")]
    public async Task mobile_version_title_from_apple_is_indexed()
    {
        // Arrange
        var harness = new EpisodeProviderTestHarness();
        var sut = harness.CreateSut();
        var podcast = _fixture.CreateYouTubeReleaseAuthorityPodcastWithNegativeDelay();
        podcast.ReleaseAuthority = null;
        podcast.AppleId = _fixture.CreateAppleId();
        var context = new IndexingContext { SkipYouTubeUrlResolving = true };
        var mobile = _fixture.CreateAppleCatalogueEpisode(b => b.WithTitle($"Episode {Phone}"));
        var plain = _fixture.CreateAppleCatalogueEpisode(b => b.WithTitle("Episode"));
        harness.AppleHandler
            .Setup(x => x.GetEpisodes(podcast, context))
            .ReturnsAsync(new EpisodeRetrievalHandlerResponse([mobile, plain], Handled: true));

        // Act
        var discovered = await sut.GetEpisodes(podcast, [], context);

        // Assert
        discovered.Should().HaveCount(2).And.Contain(mobile);
    }

    [Fact(DisplayName =
        "A 📱 title on an episode that carries both a YouTube id and a Spotify id is YouTube-sourced, so it is not indexed.")]
    public async Task mobile_version_title_with_youtube_and_spotify_ids_is_not_indexed()
    {
        // Arrange
        var harness = new EpisodeProviderTestHarness();
        var sut = harness.CreateSut();
        var podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        var context = new IndexingContext { SkipYouTubeUrlResolving = true };
        var mixed = _fixture.CreateStoredEpisodeWithYouTubeAndSpotify(podcast, title: $"Episode {Phone}");
        harness.SpotifyHandler
            .Setup(x => x.GetEpisodes(podcast, context))
            .ReturnsAsync(new EpisodeRetrievalHandlerResponse([mixed], Handled: true));

        // Act
        var discovered = await sut.GetEpisodes(podcast, [], context);

        // Assert
        discovered.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A title with no 📱 indicator, or with an unrelated emoji such as 🎬, is still indexed.")]
    public async Task titles_without_the_mobile_indicator_are_still_indexed()
    {
        // Arrange
        var harness = new EpisodeProviderTestHarness();
        var sut = harness.CreateSut();
        var podcast = _fixture.CreateYouTubeReleaseAuthorityPodcastWithNegativeDelay();
        var context = new IndexingContext { SkipSpotifyUrlResolving = true };
        var plain = _fixture.CreateYouTubeCatalogueEpisode(b => b.WithTitle("Plain title"));
        var film = _fixture.CreateYouTubeCatalogueEpisode(b => b.WithTitle("Movie night \U0001F3AC"));
        harness.YouTubeHandler
            .Setup(x => x.GetEpisodes(podcast, It.IsAny<IEnumerable<Episode>>(), context))
            .ReturnsAsync(new EpisodeRetrievalHandlerResponse([plain, film], Handled: true));

        // Act
        var discovered = await sut.GetEpisodes(podcast, [], context);

        // Assert
        discovered.Should().HaveCount(2);
    }

    [Fact(DisplayName =
        "A re-seen 📱 episode that a stored episode already holds (same YouTube id) is still returned to the merge, so the stored episode keeps receiving platform-id fill-in; it is never removed.")]
    public async Task rediscovered_mobile_version_of_a_stored_episode_is_kept_for_the_merge()
    {
        // Arrange
        var harness = new EpisodeProviderTestHarness();
        var sut = harness.CreateSut();
        var podcast = _fixture.CreateYouTubeReleaseAuthorityPodcastWithNegativeDelay();
        var context = new IndexingContext { SkipSpotifyUrlResolving = true };
        var youTubeId = _fixture.CreateYouTubeId();
        var stored = _fixture.CreateYouTubeCatalogueEpisode(b => b.WithYouTubeId(youTubeId).WithTitle($"Live stream {Phone}"));
        var reseen = _fixture.CreateYouTubeCatalogueEpisode(b => b.WithYouTubeId(youTubeId).WithTitle($"Live stream {Phone}"));
        var strangerMobile = _fixture.CreateYouTubeCatalogueEpisode(b => b.WithTitle($"Another {Phone}"));
        harness.YouTubeHandler
            .Setup(x => x.GetEpisodes(podcast, It.IsAny<IEnumerable<Episode>>(), context))
            .ReturnsAsync(new EpisodeRetrievalHandlerResponse([reseen, strangerMobile], Handled: true));

        // Act
        var discovered = await sut.GetEpisodes(podcast, [stored], context);

        // Assert
        discovered.Should().ContainSingle().Which.Should().BeSameAs(reseen);
    }

    [Theory(DisplayName =
        "MobileVersionTitle.IsMobileVersion is true when the 📱 code point appears anywhere in the title, " +
        "regardless of variation selector, joiner or whitespace, and false otherwise.")]
    [InlineData("Title \U0001F4F1", true)]
    [InlineData("\U0001F4F1 Title", true)]
    [InlineData("Ti \U0001F4F1 tle", true)]
    [InlineData("Title\U0001F4F1\uFE0F", true)]
    [InlineData("Title \u200D\U0001F4F1\u200D ", true)]
    [InlineData("Title \U0001F3AC", false)]
    [InlineData("Title", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void is_mobile_version_matches_the_phone_code_point(string? title, bool expected) =>
        MobileVersionTitle.IsMobileVersion(title).Should().Be(expected);

    [Theory(DisplayName =
        "MobileVersionTitle.AppliesTo(Episode) is true only when the title carries 📱 AND the episode has a YouTube id or url; Spotify-only and Apple-only episodes are never mobile versions.")]
    [InlineData(true, true, false, false, true)]
    [InlineData(true, true, true, false, true)]
    [InlineData(true, false, true, false, false)]
    [InlineData(true, false, false, true, false)]
    [InlineData(false, true, false, false, false)]
    [InlineData(false, true, true, false, false)]
    public void applies_to_episode_only_when_youtube_sourced_and_mobile_titled(
        bool mobileTitle, bool youTube, bool spotify, bool apple, bool expected)
    {
        // Arrange
        var episode = _fixture.CreateEpisode(e => e.Title = mobileTitle ? $"Episode {Phone}" : "Episode");
        if (youTube)
        {
            EpisodeServicePresence.SetYouTubeIdentity(episode, _fixture.CreateYouTubeId());
        }

        if (spotify)
        {
            EpisodeServicePresence.SetSpotifyIdentity(episode, _fixture.CreateSpotifyId());
        }

        if (apple)
        {
            EpisodeServicePresence.SetAppleIdentity(episode, _fixture.CreateAppleId());
        }

        // Act + Assert
        MobileVersionTitle.AppliesTo(episode).Should().Be(expected);
    }
}
