using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Cloudflare.Models;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.SocialPosting.Episodes;
using RedditPodcastPoster.Twitter.Configuration;
using RedditPodcastPoster.Twitter.Models;
using RedditPodcastPoster.Twitter.Posters;
using RedditPodcastPoster.UrlShortening.Services;

namespace RedditPodcastPoster.Twitter.Tests.BusinessRules;

/// <summary>How the automatic run applies the spread of posts over the day (#2268).</summary>
public class TweeterSpacingRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private TweetSendStatus _status = TweetSendStatus.Sent;

    public TweeterSpacingRules()
    {
        _mocker.Use(Options.Create(new TwitterOptions()));
        _mocker.GetMock<IXDailyPostSpendStore>()
            .Setup(x => x.TryReserveAsync(It.IsAny<DateOnly>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _mocker.GetMock<IShortnerService>()
            .Setup(x => x.Write(It.IsAny<PodcastEpisode>(), It.IsAny<bool>()))
            .ReturnsAsync(() => new WriteResult(true, _fixture.Create<Uri>()));
        _mocker.GetMock<ITweetPoster>()
            .Setup(x => x.PostTweet(It.IsAny<PodcastEpisode>(), It.IsAny<Uri?>(), It.IsAny<bool>()))
            .ReturnsAsync(() => new PostTweetResponse(_status));
        _mocker.GetMock<ICataloguePlayableSocialPosts>()
            .Setup(x => x.GetUntweeted())
            .ReturnsAsync(Array.Empty<PodcastEpisode>());
        var podcast = _fixture.CreatePodcast();
        _mocker.GetMock<IPodcastEpisodeProvider>()
            .Setup(x => x.GetUntweetedPodcastEpisodes(It.IsAny<bool>(), It.IsAny<IReadOnlyList<PodcastEpisode>?>()))
            .ReturnsAsync([new PodcastEpisode(podcast, _fixture.CreateStoredEpisode(podcast))]);
    }

    [Fact(DisplayName =
        "When no automatic post is due yet, then nothing is sent and no daily slot is reserved, because posts are spread over the day.")]
    public async Task nothing_is_sent_before_the_next_post_is_due()
    {
        // Arrange
        _mocker.GetMock<IXDailyPostSpendStore>()
            .Setup(x => x.ClaimAutomaticPostAsync(It.IsAny<DateTime>(), It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainTestFixture.UtcToday.AddDays(1));
        var sut = _mocker.CreateInstance<Tweeter>();

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        _mocker.GetMock<ITweetPoster>().Verify(
            x => x.PostTweet(It.IsAny<PodcastEpisode>(), It.IsAny<Uri?>(), It.IsAny<bool>()), Times.Never);
        _mocker.GetMock<IXDailyPostSpendStore>().Verify(
            x => x.TryReserveAsync(It.IsAny<DateOnly>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Theory(DisplayName =
        "When the send puts no billed post out, then the claim is released; when a post is or may be live, it is kept, because only a real post uses up the window.")]
    [InlineData(TweetSendStatus.Failed, 1)]
    [InlineData(TweetSendStatus.TooManyRequests, 1)]
    [InlineData(TweetSendStatus.Sent, 0)]
    [InlineData(TweetSendStatus.Timeout, 0)]
    public async Task claim_follows_the_daily_slot(TweetSendStatus status, int releases)
    {
        // Arrange
        _status = status;
        var sut = _mocker.CreateInstance<Tweeter>();

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        _mocker.GetMock<IXDailyPostSpendStore>().Verify(
            x => x.ReleaseAutomaticPostAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()),
            Times.Exactly(releases));
    }

    private static bool IsSpendGuardLine(object? state) =>
        state?.ToString()?.StartsWith(Tweeter.DailySpendGuardLogPrefix, StringComparison.Ordinal) == true;

    private void VerifyClaimReleased() =>
        _mocker.GetMock<IXDailyPostSpendStore>().Verify(
            x => x.ReleaseAutomaticPostAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Once);

    private void VerifyNothingSent() =>
        _mocker.GetMock<ITweetPoster>().Verify(
            x => x.PostTweet(It.IsAny<PodcastEpisode>(), It.IsAny<Uri?>(), It.IsAny<bool>()), Times.Never);

    [Fact(DisplayName =
        "When the daily slot is refused, for example a non-hero at the hero reserve line, then the claim is released and nothing is sent, because a refused item must not use up the window a hero could post in.")]
    public async Task refused_daily_slot_releases_the_claim()
    {
        // Arrange
        _mocker.GetMock<IXDailyPostSpendStore>()
            .Setup(x => x.TryReserveAsync(It.IsAny<DateOnly>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        var sut = _mocker.CreateInstance<Tweeter>();

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        VerifyClaimReleased();
        VerifyNothingSent();
    }

    [Fact(DisplayName =
        "When reserving the daily slot throws, then the claim is released and nothing is sent, because no post went out.")]
    public async Task throwing_reservation_releases_the_claim()
    {
        // Arrange
        _mocker.GetMock<IXDailyPostSpendStore>()
            .Setup(x => x.TryReserveAsync(It.IsAny<DateOnly>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException());
        var sut = _mocker.CreateInstance<Tweeter>();

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        VerifyClaimReleased();
        VerifyNothingSent();
    }

    [Fact(DisplayName =
        "When the send throws, then the claim is released, because a failed send does not use up the window.")]
    public async Task throwing_send_releases_the_claim()
    {
        // Arrange
        _mocker.GetMock<ITweetPoster>()
            .Setup(x => x.PostTweet(It.IsAny<PodcastEpisode>(), It.IsAny<Uri?>(), It.IsAny<bool>()))
            .ThrowsAsync(new InvalidOperationException());
        var sut = _mocker.CreateInstance<Tweeter>();

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        VerifyClaimReleased();
    }

    [Fact(DisplayName =
        "When the claim cannot be read or written, then nothing is sent, no daily slot is reserved and the error is logged under 'X daily spend guard', because it is the same store and the run fails closed.")]
    public async Task throwing_claim_fails_closed()
    {
        // Arrange
        _mocker.GetMock<IXDailyPostSpendStore>()
            .Setup(x => x.ClaimAutomaticPostAsync(It.IsAny<DateTime>(), It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException());
        var sut = _mocker.CreateInstance<Tweeter>();

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        VerifyNothingSent();
        _mocker.GetMock<IXDailyPostSpendStore>().Verify(
            x => x.TryReserveAsync(It.IsAny<DateOnly>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _mocker.GetMock<ILogger<Tweeter>>().Verify(
            x => x.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) => IsSpendGuardLine(state)),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }
}
