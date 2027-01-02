using Api.Models;
using Api.Resolvers;
using Api.Services.Episodes;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Cloudflare.Models;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Twitter.Builders;
using RedditPodcastPoster.Twitter.Clients;
using RedditPodcastPoster.Twitter.Configuration;
using RedditPodcastPoster.Twitter.Models;
using RedditPodcastPoster.Twitter.Posters;
using RedditPodcastPoster.UrlShortening.Extensions;
using RedditPodcastPoster.UrlShortening.Services;
using Xunit;

namespace FunctionHost.Tests.BusinessRules;

/// <summary>
/// #2216: the one-post-an-hour limit is for the automatic run only. A curator's publish goes through the real
/// <see cref="TweetPoster"/>, which the operator's targeted console post uses too.
/// </summary>
public class XManualPostCadenceRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly AutoMocker _posterMocker = new();

    public XManualPostCadenceRules()
    {
        var options = Options.Create(new TwitterOptions { MaxPosts = 1 });
        _mocker.Use(options);
        _posterMocker.Use(options);
        _posterMocker.Use(NullLogger<TweetPoster>.Instance);
        _posterMocker.GetMock<ITweetBuilder>()
            .Setup(x => x.BuildTweet(It.IsAny<PodcastEpisode>(), It.IsAny<Uri?>(), It.IsAny<bool>()))
            .ReturnsAsync(() => _fixture.CreateGuid().ToString());
        _posterMocker.GetMock<ITwitterClient>()
            .Setup(x => x.Send(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new PostTweetResponse(TweetSendStatus.Sent, TweetId: _fixture.CreateGuid().ToString()));
        _mocker.GetMock<IXDailyPostSpendStore>()
            .Setup(x => x.TryReserveAsync(It.IsAny<DateOnly>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _mocker.Use<ITweetPoster>(_posterMocker.CreateInstance<TweetPoster>());
        _mocker.Use<TimeProvider>(TimeProvider.System);
        _mocker.Use(NullLogger<ManualTweetPoster>.Instance);
        _mocker.Use<IManualTweetPoster>(_mocker.CreateInstance<ManualTweetPoster>());
        _mocker.Use(NullLogger<EpisodePublishService>.Instance);
        _mocker.GetMock<IShortnerService>()
            .Setup(x => x.Write(It.IsAny<PodcastEpisode>(), It.IsAny<bool>()))
            .ReturnsAsync(new WriteResult(true, new Uri("https://cultpodcasts.com/e/x"), false));
    }

    [Fact(DisplayName =
        "When a curator posts several episodes to X one after another and MaxPosts is 1, then every one is sent, " +
        "because the one-post-an-hour limit is for the automatic run only (#2216).")]
    public async Task curator_publish_is_not_limited_by_max_posts()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episodes = Enumerable.Range(0, 3)
            .Select(_ => _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast))
            .ToArray();
        var resolver = _mocker.GetMock<IPodcastEpisodeResolver>()
            .SetupSequence(x => x.ResolvePodcast(It.IsAny<PodcastEpisodeResolverRequest>(), It.IsAny<string>()));
        foreach (var episode in episodes)
        {
            resolver.ReturnsAsync(
                new PodcastEpisodeResolverResponse(episode, podcast, PodcastEpisodeResolveState.Resolved));
        }

        var sut = _mocker.CreateInstance<EpisodePublishService>();

        // Act
        foreach (var episode in episodes)
        {
            await sut.PublishAsync(
                new EpisodePublishRequestWrapper(podcast.Id, episode.Id, new EpisodePublishRequest { Tweet = true }),
                CancellationToken.None);
        }

        // Assert
        _posterMocker.GetMock<ITwitterClient>()
            .Verify(x => x.Send(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Exactly(episodes.Length));
        episodes.Should().OnlyContain(x => x.Tweeted);
    }
}
