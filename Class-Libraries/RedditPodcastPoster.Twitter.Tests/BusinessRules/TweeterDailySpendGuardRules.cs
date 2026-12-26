using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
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

/// <summary>
/// The X daily spend guard (#1203): every X post carries a URL and is billed at the Create-with-URL price, so the
/// tweet run reserves one slot of the persisted per-UTC-day budget before each send and stops when it is spent.
/// </summary>
public class TweeterDailySpendGuardRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    private int _releaseOffset;

    /// <summary>Each episode created is older than the one before, so recency ranking keeps creation order (#1989).</summary>
    private DateTime NextRelease() => DomainTestFixture.UtcToday.AddHours(-1 - _releaseOffset++);
    private readonly FakeTimeProvider _time;

    public TweeterDailySpendGuardRules()
    {
        _time = new FakeTimeProvider(new DateTimeOffset(DomainTestFixture.UtcToday.AddHours(12), TimeSpan.Zero));
        _mocker.Use<TimeProvider>(_time);
        _mocker.GetMock<IShortnerService>()
            .Setup(x => x.Write(It.IsAny<PodcastEpisode>(), It.IsAny<bool>()))
            .ReturnsAsync(() => new WriteResult(true, _fixture.Create<Uri>()));
        _mocker.GetMock<ICataloguePlayableSocialPosts>()
            .Setup(x => x.GetUntweeted())
            .ReturnsAsync(Array.Empty<PodcastEpisode>());
        _mocker.GetMock<IXDailyPostSpendStore>()
            .Setup(x => x.TryReserveAsync(It.IsAny<DateOnly>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
    }

    private void UseOptions(decimal dailyBudgetDollars = 2.00m, int maxPosts = 10) =>
        _mocker.Use(Options.Create(new TwitterOptions
        {
            MaxPosts = maxPosts,
            DailyBudgetDollars = dailyBudgetDollars
        }));

    private DateOnly Today => DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime);

    private PodcastEpisode CreateEpisode()
    {
        var podcast = _fixture.CreatePodcast();
        return new PodcastEpisode(podcast, _fixture.CreateStoredEpisode(podcast, e => e.ReleaseUtc = NextRelease()));
    }

    private void SetupPodcasts(params PodcastEpisode[] items) =>
        _mocker.GetMock<IPodcastEpisodeProvider>()
            .Setup(x => x.GetUntweetedPodcastEpisodes(It.IsAny<bool>(), It.IsAny<IReadOnlyList<PodcastEpisode>?>()))
            .ReturnsAsync(items);

    private void PosterReturns(PodcastEpisode item, TweetSendStatus status) =>
        _mocker.GetMock<ITweetPoster>()
            .Setup(x => x.PostTweet(item, It.IsAny<Uri?>(), It.IsAny<bool>()))
            .ReturnsAsync(new PostTweetResponse(status));

    private void VerifyPosted(PodcastEpisode item, Times times) =>
        _mocker.GetMock<ITweetPoster>().Verify(x => x.PostTweet(item, It.IsAny<Uri?>(), It.IsAny<bool>()), times);

    private void VerifyReleased(DateOnly day, Times times) =>
        _mocker.GetMock<IXDailyPostSpendStore>()
            .Verify(x => x.ReleaseAsync(day, It.IsAny<CancellationToken>()), times);

    [Fact(DisplayName =
        "When the daily URL-post cap is already spent, then no further X post is sent and the run stops with the 'X daily spend guard' warning, because X bills every URL post and the daily budget is a hard stop.")]
    public async Task spent_daily_cap_stops_further_url_posts()
    {
        // Arrange
        UseOptions();
        var first = CreateEpisode();
        var second = CreateEpisode();
        var third = CreateEpisode();
        SetupPodcasts(first, second, third);
        PosterReturns(first, TweetSendStatus.Sent);
        PosterReturns(second, TweetSendStatus.Sent);
        PosterReturns(third, TweetSendStatus.Sent);
        _mocker.GetMock<IXDailyPostSpendStore>()
            .SetupSequence(x => x.TryReserveAsync(It.IsAny<DateOnly>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true)
            .ReturnsAsync(false);
        var sut = _mocker.CreateInstance<Tweeter>();

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        VerifyPosted(first, Times.Once());
        VerifyPosted(second, Times.Never());
        VerifyPosted(third, Times.Never());
        _mocker.GetMock<ICataloguePlayableSocialPosts>().Verify(x => x.GetUntweeted(), Times.Once);
        _mocker.GetMock<ILogger<Tweeter>>().Verify(
            x => x.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) =>
                    state != null && (state.ToString() ?? string.Empty).Contains(Tweeter.DailySpendGuardLogPrefix, StringComparison.Ordinal)),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.AtLeastOnce);
    }

    [Fact(DisplayName =
        "When a post is reserved, then the slot is taken against today's UTC date, and on the next UTC day against the new date, because the daily budget resets with the UTC day.")]
    public async Task reservation_uses_the_current_utc_day_and_resets_next_day()
    {
        // Arrange
        UseOptions();
        var first = CreateEpisode();
        var second = CreateEpisode();
        SetupPodcasts(first);
        PosterReturns(first, TweetSendStatus.Sent);
        PosterReturns(second, TweetSendStatus.Sent);
        var sut = _mocker.CreateInstance<Tweeter>();
        var today = Today;

        // Act
        await sut.Tweet(youTubeRefreshed: true);
        _time.Advance(TimeSpan.FromDays(1));
        SetupPodcasts(second);
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        var store = _mocker.GetMock<IXDailyPostSpendStore>();
        store.Verify(x => x.TryReserveAsync(today, It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Once);
        store.Verify(x => x.TryReserveAsync(today.AddDays(1), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Theory(DisplayName =
        "When X did not take the post (failed, refused, duplicate, untweetable), then the reserved slot is released, because a post that never went out must not consume the daily budget.")]
    [InlineData(TweetSendStatus.Failed)]
    [InlineData(TweetSendStatus.TooManyRequests)]
    [InlineData(TweetSendStatus.PaymentRequired)]
    [InlineData(TweetSendStatus.AuthenticationFailed)]
    [InlineData(TweetSendStatus.DuplicateForbidden)]
    [InlineData(TweetSendStatus.Untweetable)]
    public async Task a_post_that_did_not_go_out_releases_its_slot(TweetSendStatus status)
    {
        // Arrange
        UseOptions();
        var item = CreateEpisode();
        SetupPodcasts(item);
        PosterReturns(item, status);
        var sut = _mocker.CreateInstance<Tweeter>();

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        VerifyReleased(Today, Times.Once());
    }

    [Theory(DisplayName =
        "When a post went out or may be live (sent, sent but unsaved, server error, timeout), then its slot stays reserved, because possibly-live posts are billed and the guard errs on the side of not overspending.")]
    [InlineData(TweetSendStatus.Sent)]
    [InlineData(TweetSendStatus.SentNotSaved)]
    [InlineData(TweetSendStatus.ServerError)]
    [InlineData(TweetSendStatus.Timeout)]
    public async Task a_post_that_may_be_live_keeps_its_slot(TweetSendStatus status)
    {
        // Arrange
        UseOptions();
        var item = CreateEpisode();
        SetupPodcasts(item);
        PosterReturns(item, status);
        var sut = _mocker.CreateInstance<Tweeter>();

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        VerifyReleased(Today, Times.Never());
    }

    [Fact(DisplayName =
        "When sending a post throws, then its slot is released, because a post that threw before X answered must not consume the daily budget.")]
    public async Task a_post_that_throws_releases_its_slot()
    {
        // Arrange
        UseOptions();
        var item = CreateEpisode();
        SetupPodcasts(item);
        _mocker.GetMock<ITweetPoster>()
            .Setup(x => x.PostTweet(item, It.IsAny<Uri?>(), It.IsAny<bool>()))
            .ThrowsAsync(new InvalidOperationException("synthetic"));
        var sut = _mocker.CreateInstance<Tweeter>();

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        VerifyReleased(Today, Times.Once());
    }

    [Fact(DisplayName =
        "When the spend store cannot be reached, then the run stops without posting, because an unknown daily total must fail closed rather than risk overspending.")]
    public async Task unreachable_spend_store_fails_closed()
    {
        // Arrange
        UseOptions();
        var item = CreateEpisode();
        SetupPodcasts(item);
        PosterReturns(item, TweetSendStatus.Sent);
        _mocker.GetMock<IXDailyPostSpendStore>()
            .Setup(x => x.TryReserveAsync(It.IsAny<DateOnly>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("synthetic"));
        var sut = _mocker.CreateInstance<Tweeter>();

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        VerifyPosted(item, Times.Never());
    }

    [Theory(DisplayName =
        "When the daily budget is configured in dollars, then the posts-per-day cap is floor(dollars / 0.20) and is what the guard reserves against, because X bills 0.20 dollars per URL post (default 2.00 dollars is 10 posts).")]
    [InlineData(2.00, 10)]
    [InlineData(3.00, 15)]
    [InlineData(0.50, 2)]
    [InlineData(0.19, 0)]
    public async Task configured_dollars_derive_the_cap(double dollars, int expectedCap)
    {
        // Arrange
        UseOptions(dailyBudgetDollars: (decimal)dollars);
        var item = CreateEpisode();
        SetupPodcasts(item);
        PosterReturns(item, TweetSendStatus.Sent);
        var sut = _mocker.CreateInstance<Tweeter>();

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        new TwitterOptions { DailyBudgetDollars = (decimal)dollars }.DailyUrlPostCap.Should().Be(expectedCap);
        _mocker.GetMock<IXDailyPostSpendStore>().Verify(
            x => x.TryReserveAsync(Today, expectedCap, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "When the options are left at their defaults, then the daily budget is 2 dollars and the cap is 10 URL posts, because Jon set 2 dollars per day on 20 Dec 2026.")]
    public void defaults_are_two_dollars_and_ten_posts()
    {
        // Arrange / Act
        var options = new TwitterOptions();

        // Assert
        options.DailyBudgetDollars.Should().Be(2.00m);
        options.UrlPostCostDollars.Should().Be(0.20m);
        options.DailyUrlPostCap.Should().Be(10);
    }
}
