using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Twitter.Configuration;
using RedditPodcastPoster.Twitter.Models;
using RedditPodcastPoster.Twitter.Posters;
using Xunit;

namespace RedditPodcastPoster.Twitter.Tests.BusinessRules;

/// <summary>
/// X posts made by hand (#2321): counted or not as the person chooses, refused when counted and the day's limit is
/// spent, and always delaying the next automatic post.
/// </summary>
public class ManualTweetDailyLimitRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly TwitterOptions _options = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(DomainTestFixture.UtcToday.AddHours(9)));
    private readonly PodcastEpisode _item;
    private TweetSendStatus _status = TweetSendStatus.Sent;

    public ManualTweetDailyLimitRules()
    {
        var podcast = _fixture.CreatePodcast();
        _item = new PodcastEpisode(podcast, _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast));
        _mocker.Use<TimeProvider>(_time);
        _mocker.Use(Options.Create(_options));
        _mocker.Use(NullLogger<ManualTweetPoster>.Instance);
        _mocker.GetMock<ITweetPoster>()
            .Setup(x => x.PostTweet(_item, It.IsAny<Uri?>(), It.IsAny<bool>()))
            .ReturnsAsync(() => new PostTweetResponse(_status));
        GivenRoomInTheDay(true);
    }

    private DateOnly Today => DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime);

    private Mock<IXDailyPostSpendStore> Store => _mocker.GetMock<IXDailyPostSpendStore>();

    private void GivenRoomInTheDay(bool room) =>
        Store.Setup(x => x.TryReserveAsync(It.IsAny<DateOnly>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(room);

    private Task<ManualTweetResult> Post(bool counted) =>
        _mocker.CreateInstance<ManualTweetPoster>().PostTweet(_item, null, false, counted);

    private void VerifySent(Times times) =>
        _mocker.GetMock<ITweetPoster>()
            .Verify(x => x.PostTweet(_item, It.IsAny<Uri?>(), It.IsAny<bool>()), times);

    private void VerifyReleased(Times times) =>
        Store.Verify(x => x.ReleaseAsync(Today, It.IsAny<CancellationToken>()), times);

    private void VerifyRecorded(Times times) =>
        Store.Verify(x => x.RecordManualPostAsync(_time.GetUtcNow().UtcDateTime, It.IsAny<CancellationToken>()), times);

    [Fact(DisplayName =
        "When a post by hand counts towards the daily limit, then it takes a slot of the full daily cap before it is sent and delays the next automatic post.")]
    public async Task counted_post_takes_a_slot_and_delays_the_automatic_post()
    {
        // Arrange
        _options.HeroReserveSlots = 2;

        // Act
        var result = await Post(counted: true);

        // Assert
        result.Refusal.Should().Be(ManualTweetRefusal.None);
        Store.Verify(x => x.TryReserveAsync(Today, _options.DailyUrlPostCap, It.IsAny<CancellationToken>()),
            Times.Once);
        VerifySent(Times.Once());
        VerifyReleased(Times.Never());
        VerifyRecorded(Times.Once());
    }

    [Fact(DisplayName =
        "When a post by hand does not count towards the daily limit, then it is sent without touching the day's count, even with the limit spent, and still delays the next automatic post.")]
    public async Task uncounted_post_takes_no_slot()
    {
        // Arrange
        GivenRoomInTheDay(false);

        // Act
        var result = await Post(counted: false);

        // Assert
        result.Response!.TweetSendStatus.Should().Be(TweetSendStatus.Sent);
        Store.Verify(
            x => x.TryReserveAsync(It.IsAny<DateOnly>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Never);
        VerifyReleased(Times.Never());
        VerifyRecorded(Times.Once());
    }

    [Fact(DisplayName =
        "When a post by hand counts towards the daily limit and the limit is spent, then it is not sent and the refusal says the limit is spent.")]
    public async Task counted_post_is_refused_at_the_cap()
    {
        // Arrange
        GivenRoomInTheDay(false);

        // Act
        var result = await Post(counted: true);

        // Assert
        result.Refusal.Should().Be(ManualTweetRefusal.DailyLimitSpent);
        result.Response.Should().BeNull();
        VerifySent(Times.Never());
        VerifyRecorded(Times.Never());
    }

    [Fact(DisplayName =
        "When a post by hand counts towards the daily limit and the day's count cannot be read, then it is not sent, because the limit fails closed.")]
    public async Task counted_post_is_refused_when_the_count_is_unreadable()
    {
        // Arrange
        Store.Setup(x => x.TryReserveAsync(It.IsAny<DateOnly>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("synthetic"));

        // Act
        var result = await Post(counted: true);

        // Assert
        result.Refusal.Should().Be(ManualTweetRefusal.DailyLimitUnavailable);
        VerifySent(Times.Never());
    }

    [Theory(DisplayName =
        "When no billed post went out for a counted post by hand, then its slot is released and the next automatic post is not delayed.")]
    [InlineData(TweetSendStatus.Failed)]
    [InlineData(TweetSendStatus.TooManyRequests)]
    [InlineData(TweetSendStatus.PaymentRequired)]
    [InlineData(TweetSendStatus.AuthenticationFailed)]
    [InlineData(TweetSendStatus.DuplicateForbidden)]
    [InlineData(TweetSendStatus.Untweetable)]
    public async Task unsent_counted_post_releases_its_slot(TweetSendStatus status)
    {
        // Arrange
        _status = status;

        // Act
        await Post(counted: true);

        // Assert
        VerifyReleased(Times.Once());
        VerifyRecorded(Times.Never());
    }

    [Theory(DisplayName =
        "When a post by hand is or may be live, then it keeps its slot and delays the next automatic post.")]
    [InlineData(TweetSendStatus.Sent)]
    [InlineData(TweetSendStatus.SentNotSaved)]
    [InlineData(TweetSendStatus.ServerError)]
    [InlineData(TweetSendStatus.Timeout)]
    public async Task post_that_may_be_live_keeps_its_slot(TweetSendStatus status)
    {
        // Arrange
        _status = status;

        // Act
        await Post(counted: true);

        // Assert
        VerifyReleased(Times.Never());
        VerifyRecorded(Times.Once());
    }

    [Fact(DisplayName =
        "When sending a counted post by hand throws, then its slot is released and the error reaches the caller.")]
    public async Task throwing_send_releases_the_slot()
    {
        // Arrange
        _mocker.GetMock<ITweetPoster>()
            .Setup(x => x.PostTweet(_item, It.IsAny<Uri?>(), It.IsAny<bool>()))
            .ThrowsAsync(new InvalidOperationException("synthetic"));

        // Act
        var post = () => Post(counted: true);

        // Assert
        await post.Should().ThrowAsync<InvalidOperationException>();
        VerifyReleased(Times.Once());
        VerifyRecorded(Times.Never());
    }
}
