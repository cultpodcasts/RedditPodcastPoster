using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Posting;
using RedditPodcastPoster.People.Resolvers;
using RedditPodcastPoster.SocialPosting.Factories;
using RedditPodcastPoster.Subjects.HashTags;
using RedditPodcastPoster.Text.Enrichers;
using RedditPodcastPoster.Text.Sanitisers;
using RedditPodcastPoster.Twitter.Builders;
using RedditPodcastPoster.Twitter.Configuration;

namespace RedditPodcastPoster.Twitter.Tests.BusinessRules;

public class TweetBuilderEndHashTagDedupeRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    public TweetBuilderEndHashTagDedupeRules()
    {
        _mocker.Use<IHashTagEnricher>(new HashTagEnricher());
        _mocker.Use(Options.Create(new TwitterOptions
        {
            ConsumerKey = "k",
            ConsumerSecret = "s",
            AccessToken = "t",
            AccessTokenSecret = "ts",
            HashTag = null,
            WithEpisodeUrl = false
        }));
        _mocker.GetMock<IHashTagProvider>()
            .Setup(x => x.GetHashTags(It.IsAny<List<string>>()))
            .ReturnsAsync(new List<HashTag>());
        _mocker.GetMock<IPersonGuestHandleResolver>()
            .Setup(x => x.Resolve(It.IsAny<Episode>()))
            .ReturnsAsync((Array.Empty<string>(), Array.Empty<string>()));
    }

    [Fact(DisplayName =
        "TweetBuilder: when enrichment writes a compacted person tag into the title and the podcast HashTag is the same tag body, then the tweet contains that hashtag once, because end tags skip bodies already linked in the enriched title.")]
    public async Task enrichment_title_tag_is_not_repeated_on_end_line()
    {
        // Arrange
        const string enrichmentPhrase = "Guest Name";
        const string podcastHashTag = "#GuestName";
        const string title = "Guest Name On The Show : How The Pattern Feels";
        var podcast = _fixture.CreatePodcast(p =>
        {
            p.HashTag = podcastHashTag;
            p.EnrichmentHashTags = [enrichmentPhrase];
            p.TwitterHandle = string.Empty;
        });
        var youTubeId = _fixture.CreateYouTubeId();
        var episode = _fixture.CreateStoredEpisode(podcast, e =>
        {
            e.Title = title;
            e.Subjects = [];
            e.HashTag = null;
            e.Guests = null;
            e.Urls = new ServiceUrls { YouTube = new Uri($"https://youtu.be/{youTubeId}") };
        });
        SetupPostModel(title, podcast);
        var sut = _mocker.CreateInstance<TweetBuilder>();

        // Act
        var tweet = await sut.BuildTweet(new PodcastEpisode(podcast, episode), null);

        // Assert
        CountIgnoreCase(tweet, "#GuestName").Should().Be(1);
        tweet.Should().Contain("\"#GuestName On The Show : How The Pattern Feels\"");
    }

    [Fact(DisplayName =
        "TweetBuilder: when the sanitised title already contains a hashtag that is also the podcast HashTag, then the tweet contains that hashtag once, because end tags skip bodies already present in the title.")]
    public async Task title_already_hashtagged_is_not_repeated_on_end_line()
    {
        // Arrange
        const string podcastHashTag = "#GuestName";
        const string title = "#GuestName Speaks : How The Pattern Feels";
        var podcast = _fixture.CreatePodcast(p =>
        {
            p.HashTag = podcastHashTag;
            p.EnrichmentHashTags = null;
            p.TwitterHandle = string.Empty;
        });
        var youTubeId = _fixture.CreateYouTubeId();
        var episode = _fixture.CreateStoredEpisode(podcast, e =>
        {
            e.Title = title;
            e.Subjects = [];
            e.HashTag = null;
            e.Guests = null;
            e.Urls = new ServiceUrls { YouTube = new Uri($"https://youtu.be/{youTubeId}") };
        });
        SetupPostModel(title, podcast);
        var sut = _mocker.CreateInstance<TweetBuilder>();

        // Act
        var tweet = await sut.BuildTweet(new PodcastEpisode(podcast, episode), null);

        // Assert
        CountIgnoreCase(tweet, "#GuestName").Should().Be(1);
    }

    private void SetupPostModel(string title, Podcast podcast)
    {
        _mocker.GetMock<ITextSanitiser>()
            .Setup(x => x.SanitiseTitle(It.IsAny<PostModel>()))
            .ReturnsAsync(title);
        _mocker.GetMock<ITextSanitiser>()
            .Setup(x => x.SanitisePodcastName(It.IsAny<PostModel>()))
            .Returns(podcast.Name);
        _mocker.GetMock<IPostModelFactory>()
            .Setup(x => x.ToPostModel(It.IsAny<(PodcastBase, IEnumerable<Episode>)>(), It.IsAny<bool>()))
            .Returns((ValueTuple<PodcastBase, IEnumerable<Episode>> pe, bool _) =>
                new PostModel(
                    pe.Item1.Name,
                    string.Empty,
                    string.Empty,
                    [
                        new EpisodePost(
                            pe.Item2.First().Title,
                            pe.Item2.First().Urls.YouTube,
                            pe.Item2.First().Urls.Spotify,
                            pe.Item2.First().Urls.Apple,
                            pe.Item2.First().ReleaseUtc.ToString("o"),
                            pe.Item2.First().Length.ToString(),
                            pe.Item2.First().Description,
                            pe.Item2.First().Id.ToString(),
                            pe.Item2.First().ReleaseUtc,
                            pe.Item2.First().Subjects.ToArray(),
                            pe.Item2.First().Urls.BBC,
                            pe.Item2.First().Urls.InternetArchive)
                    ],
                    null,
                    [],
                    []));
    }

    private static int CountIgnoreCase(string text, string token) =>
        Regex.Matches(text, Regex.Escape(token), RegexOptions.IgnoreCase).Count;
}
