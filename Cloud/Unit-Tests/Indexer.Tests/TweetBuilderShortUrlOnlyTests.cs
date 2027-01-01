using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.SocialPosting.Factories;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Extensions;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Posting;
using RedditPodcastPoster.People.Resolvers;
using RedditPodcastPoster.Subjects.HashTags;
using RedditPodcastPoster.Text.Enrichers;
using RedditPodcastPoster.Text.Sanitisers;
using RedditPodcastPoster.Twitter.Builders;
using RedditPodcastPoster.Twitter.Configuration;
using Xunit;

namespace Indexer.Tests;

public class TweetBuilderShortUrlOnlyTests
{
    private readonly DomainTestFixture _fixture = new();

    [Fact(DisplayName =
        "When ShortUrlOnlyWhenShareImage is enabled and KV has a share image, the tweet body uses only the short URL and omits platform links.")]
    public async Task Has_share_image_tweet_is_short_url_only()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        var podcastEpisode = new PodcastEpisode(podcast, episode);
        var shortUrl = new Uri($"https://s.cultpodcasts.com/{_fixture.CreateGuid():N}");
        var platformHost = episode.Urls.YouTube!.Host;
        var sut = CreateSut(withEpisodeUrl: false, shortUrlOnlyWhenShareImage: true);

        // Act
        var tweet = await sut.BuildTweet(podcastEpisode, shortUrl, hasShareImage: true);

        // Assert
        tweet.Should().Contain(shortUrl.ToString());
        tweet.Should().NotContain(platformHost);
    }

    [Fact(DisplayName =
        "When ShortUrlOnlyWhenShareImage is disabled, a share image does not remove the platform URL from the tweet.")]
    public async Task Share_image_with_short_url_only_disabled_keeps_platform_url()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        var podcastEpisode = new PodcastEpisode(podcast, episode);
        var shortUrl = new Uri($"https://s.cultpodcasts.com/{_fixture.CreateGuid():N}");
        var platformUrl = episode.Urls.YouTube!;
        var sut = CreateSut(withEpisodeUrl: false, shortUrlOnlyWhenShareImage: false);

        // Act
        var tweet = await sut.BuildTweet(podcastEpisode, shortUrl, hasShareImage: true);

        // Assert
        tweet.Should().Contain(platformUrl.ToString());
    }

    [Fact(DisplayName =
        "When shortener KV has no share image, the tweet body still includes the primary platform URL.")]
    public async Task No_share_image_tweet_includes_platform_url()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        var podcastEpisode = new PodcastEpisode(podcast, episode);
        var shortUrl = new Uri($"https://s.cultpodcasts.com/{_fixture.CreateGuid():N}");
        var platformUrl = episode.Urls.YouTube!;
        var sut = CreateSut(withEpisodeUrl: false, shortUrlOnlyWhenShareImage: true);

        // Act
        var tweet = await sut.BuildTweet(podcastEpisode, shortUrl, hasShareImage: false);

        // Assert
        tweet.Should().Contain(platformUrl.ToString());
    }

    [Fact(DisplayName =
        "When ShortUrlOnlyWhenShareImage is enabled and KV has a share image, the tweet title can be longer because only one URL is posted.")]
    public async Task Has_share_image_allows_longer_tweet_title_than_dual_url_post()
    {
        // Arrange — length literal is the truncation boundary under test
        var longTitle = new string('x', 220);
        var podcast = _fixture.CreatePodcast(p => p.Name = "Show");
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast, title: longTitle);
        episode.Subjects = ["Subject"];
        var podcastEpisode = new PodcastEpisode(podcast, episode);
        var shortUrl = new Uri($"https://s.cultpodcasts.com/{_fixture.CreateGuid():N}");
        var sut = CreateSut(withEpisodeUrl: true, shortUrlOnlyWhenShareImage: true);

        // Act
        var shortOnly = await sut.BuildTweet(podcastEpisode, shortUrl, hasShareImage: true);
        var dualUrl = await sut.BuildTweet(podcastEpisode, shortUrl, hasShareImage: false);

        // Assert
        QuotedTitleLength(shortOnly).Should().BeGreaterThan(QuotedTitleLength(dualUrl));
    }

    [Fact(DisplayName =
        "When a curator removed the episode's image, the tweet uses only the short URL even without a share image, because X would build the card from the YouTube link and show the removed art (#1500).")]
    public async Task Image_removed_tweet_is_short_url_only()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        episode.ImageRemoved = true;
        var podcastEpisode = new PodcastEpisode(podcast, episode);
        var shortUrl = new Uri($"https://s.cultpodcasts.com/{_fixture.CreateGuid():N}");
        var platformHost = episode.Urls.YouTube!.Host;
        var sut = CreateSut(withEpisodeUrl: true, shortUrlOnlyWhenShareImage: false);

        // Act
        var tweet = await sut.BuildTweet(podcastEpisode, shortUrl, hasShareImage: false);

        // Assert
        tweet.Should().Contain(shortUrl.ToString());
        tweet.Should().NotContain(platformHost);
    }

    [Fact(DisplayName =
        "When a curator removed the episode's image and short-link creation failed, the tweet links the full site episode URL and omits YouTube and Spotify URLs, because X would card the art the curator removed (#1503).")]
    public async Task Image_removed_without_short_url_links_site_episode_url()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeAndSpotify(podcast);
        episode.ImageRemoved = true;
        var podcastEpisode = new PodcastEpisode(podcast, episode);
        var siteUrl = podcastEpisode.ToEpisodeUrl();
        var youTubeUrl = episode.Urls.YouTube!;
        var spotifyUrl = episode.Urls.Spotify!;
        var sut = CreateSut(withEpisodeUrl: true, shortUrlOnlyWhenShareImage: false);

        // Act
        var tweet = await sut.BuildTweet(podcastEpisode, shortUrl: null, hasShareImage: false);

        // Assert
        tweet.Should().Contain(siteUrl);
        tweet.Should().NotContain(youTubeUrl.ToString());
        tweet.Should().NotContain(youTubeUrl.Host);
        tweet.Should().NotContain(spotifyUrl.ToString());
        tweet.Should().NotContain(spotifyUrl.Host);
    }

    private static int QuotedTitleLength(string post)
    {
        var start = post.IndexOf('"') + 1;
        var end = post.IndexOf('"', start);
        return end - start;
    }

    private TweetBuilder CreateSut(bool withEpisodeUrl, bool shortUrlOnlyWhenShareImage)
    {
        var mocker = new AutoMocker();
        mocker.GetMock<ITextSanitiser>()
            .Setup(x => x.SanitiseTitle(It.IsAny<PostModel>()))
            .ReturnsAsync((PostModel pm) => pm.EpisodeTitle);
        mocker.GetMock<ITextSanitiser>()
            .Setup(x => x.SanitisePodcastName(It.IsAny<PostModel>()))
            .Returns((PostModel pm) => pm.PodcastName);

        mocker.GetMock<IHashTagEnricher>()
            .Setup(x => x.AddHashTag(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>()))
            .Returns((string input, string _, string? _) => (input, false));

        mocker.GetMock<IHashTagProvider>()
            .Setup(x => x.GetHashTags(It.IsAny<List<string>>()))
            .ReturnsAsync(new List<HashTag>());

        mocker.GetMock<IPostModelFactory>()
            .Setup(x => x.ToPostModel(It.IsAny<(PodcastBase, IEnumerable<Episode>)>(), It.IsAny<bool>()))
            .Returns((
                (PodcastBase Podcast, IEnumerable<Episode> Episodes) pe,
                bool _) => new PostModel(
                pe.Podcast.Name,
                string.Empty,
                string.Empty,
                pe.Episodes.Select(e => new EpisodePost(
                    e.Title,
                    e.Urls.YouTube,
                    e.Urls.Spotify,
                    e.Urls.Apple,
                    e.ReleaseUtc.ToString("d MMM yyyy"),
                    e.Length.ToString(@"\[h\:mm\:ss\]"),
                    e.Description,
                    e.Id.ToString(),
                    e.ReleaseUtc,
                    e.Subjects.ToArray(),
                    e.Urls.BBC,
                    e.Urls.InternetArchive)),
                null,
                [],
                []));

        mocker.GetMock<IPersonGuestHandleResolver>()
            .Setup(x => x.Resolve(It.IsAny<Episode>()))
            .ReturnsAsync((Array.Empty<string>(), Array.Empty<string>()));

        mocker.Use(Options.Create(new TwitterOptions
        {
            ConsumerKey = "k",
            ConsumerSecret = "s",
            AccessToken = "t",
            AccessTokenSecret = "ts",
            WithEpisodeUrl = withEpisodeUrl,
            ShortUrlOnlyWhenShareImage = shortUrlOnlyWhenShareImage
        }));

        return mocker.CreateInstance<TweetBuilder>();
    }
}
