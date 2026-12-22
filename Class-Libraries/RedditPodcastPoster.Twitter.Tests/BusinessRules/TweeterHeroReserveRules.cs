using FluentAssertions;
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

/// <summary>
/// The hero reserve (#1993, docs/budgeted-x-posting.md D3b): the last K of the day's URL-post slots may only be
/// spent on heroes. The persisted day count is the only state; a non-hero reserves against <c>cap - K</c>.
/// </summary>
public class TweeterHeroReserveRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<PodcastEpisode> _posted = [];
    private readonly List<int> _capsRequested = [];
    private int _spent;

    public TweeterHeroReserveRules()
    {
        // A faithful in-memory day counter: the store refuses once the count reaches the cap it is asked about.
        _mocker.GetMock<IXDailyPostSpendStore>()
            .Setup(x => x.TryReserveAsync(It.IsAny<DateOnly>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((DateOnly _, int cap, CancellationToken _) =>
            {
                _capsRequested.Add(cap);
                if (_spent >= cap)
                {
                    return false;
                }

                _spent++;
                return true;
            });
        _mocker.GetMock<IShortnerService>()
            .Setup(x => x.Write(It.IsAny<PodcastEpisode>(), It.IsAny<bool>()))
            .ReturnsAsync(() => new WriteResult(true, _fixture.Create<Uri>()));
        _mocker.GetMock<ITweetPoster>()
            .Setup(x => x.PostTweet(It.IsAny<PodcastEpisode>(), It.IsAny<Uri?>(), It.IsAny<bool>()))
            .Callback<PodcastEpisode, Uri?, bool>((item, _, _) => _posted.Add(item))
            .ReturnsAsync(new PostTweetResponse(TweetSendStatus.Sent));
        _mocker.GetMock<ICataloguePlayableSocialPosts>()
            .Setup(x => x.GetUntweeted())
            .ReturnsAsync(Array.Empty<PodcastEpisode>());
        _mocker.GetMock<IXPostRankingInputs>()
            .Setup(x => x.GetCuratorRanks()).ReturnsAsync(new Dictionary<Guid, int>());
        SetupHeroes();
    }

    private void UseOptions(int reserve, int maxPosts = 10) =>
        _mocker.Use(Options.Create(new TwitterOptions { MaxPosts = maxPosts, HeroReserveSlots = reserve }));

    private PodcastEpisode Item(int hoursAgo)
    {
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisode(podcast,
            e => e.ReleaseUtc = DomainTestFixture.UtcToday.AddHours(-hoursAgo));
        return new PodcastEpisode(podcast, episode);
    }

    private PodcastEpisode[] Items(int count) => Enumerable.Range(1, count).Select(Item).ToArray();

    private void SetupPodcasts(IEnumerable<PodcastEpisode> items) =>
        _mocker.GetMock<IPodcastEpisodeProvider>()
            .Setup(x => x.GetUntweetedPodcastEpisodes(It.IsAny<bool>(), It.IsAny<IReadOnlyList<PodcastEpisode>?>()))
            .ReturnsAsync(items.ToArray());

    private void SetupHeroes(params PodcastEpisode[] heroes) =>
        _mocker.GetMock<IXPostRankingInputs>()
            .Setup(x => x.GetHeroEpisodeIds())
            .ReturnsAsync(heroes.Select(x => x.Episode.Id).ToHashSet());

    private static bool LogStateContains(object? state, string fragment) =>
        state != null && (state.ToString() ?? string.Empty).Contains(fragment, StringComparison.Ordinal);

    private void VerifyLog(LogLevel level, string fragment, Times times) =>
        _mocker.GetMock<ILogger<Tweeter>>().Verify(
            x => x.Log(
                level,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) => LogStateContains(state, fragment)),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            times);

    [Fact(DisplayName =
        "When the hero reserve is left at its default of 0, then posting is identical to before: ranking order is unchanged, every ranked item is posted up to the daily cap of 10, each reserve asks for the full cap, and no 'X post budget' line is logged, because K = 0 is no behaviour change.")]
    public async Task default_reserve_of_zero_changes_nothing()
    {
        // Arrange
        UseOptions(reserve: 0);
        var items = Items(12);
        SetupPodcasts(items);
        SetupHeroes(items[11]);
        var sut = _mocker.CreateInstance<Tweeter>();

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        var expected = new[] { items[11] }.Concat(items.Take(9)).ToArray();
        _posted.Should().Equal(expected);
        _capsRequested.Should().OnlyContain(cap => cap == 10);
        VerifyLog(LogLevel.Information, Tweeter.BudgetLogPrefix, Times.Never());
        VerifyLog(LogLevel.Warning, Tweeter.BudgetLogPrefix, Times.Never());
    }

    [Fact(DisplayName =
        "When K is 3 and 7 slots are already spent, then a non-hero is refused at the reserve line and logged at Information with the 'X post budget' prefix, and the run stops with the item left untweeted, because the last K slots are for heroes only.")]
    public async Task non_hero_is_blocked_at_the_reserve_line()
    {
        // Arrange
        UseOptions(reserve: 3);
        _spent = 7;
        var items = Items(2);
        SetupPodcasts(items);
        var sut = _mocker.CreateInstance<Tweeter>();

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        _posted.Should().BeEmpty();
        _capsRequested.Should().Equal(7);
        VerifyLog(LogLevel.Information, Tweeter.BudgetLogPrefix, Times.Once());
    }

    [Fact(DisplayName =
        "When K is 3 and only the reserved slots are left, then a hero is still posted into a reserved slot and the non-heroes behind it are not, because heroes may use the reserved slots.")]
    public async Task hero_uses_a_reserved_slot()
    {
        // Arrange
        UseOptions(reserve: 3);
        _spent = 7;
        var items = Items(3);
        var hero = items[2];
        SetupPodcasts(items);
        SetupHeroes(hero);
        var sut = _mocker.CreateInstance<Tweeter>();

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        _posted.Should().Equal(hero);
        _spent.Should().Be(8);
        _capsRequested.Should().Equal(10, 7);
    }

    [Fact(DisplayName =
        "When K is 3 and nothing is spent yet, then 7 non-heroes are posted and the 8th is held back untweeted for a later run, because the held-back item carries over (D4) and no state is lost.")]
    public async Task held_back_non_hero_carries_over()
    {
        // Arrange
        UseOptions(reserve: 3);
        var items = Items(9);
        SetupPodcasts(items);
        var sut = _mocker.CreateInstance<Tweeter>();

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        _posted.Should().Equal(items.Take(7));
        _spent.Should().Be(7);
        _posted.Should().NotContain(items[7]);
    }

    [Fact(DisplayName =
        "When K is at or above the daily cap, then no non-hero is posted and a hero still is, because only heroes may spend any slot.")]
    public async Task reserve_at_or_above_the_cap_posts_only_heroes()
    {
        // Arrange
        UseOptions(reserve: 25);
        var items = Items(3);
        var hero = items[1];
        SetupPodcasts(items);
        SetupHeroes(hero);
        var sut = _mocker.CreateInstance<Tweeter>();

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        _posted.Should().Equal(hero);
        VerifyLog(LogLevel.Information, Tweeter.BudgetLogPrefix, Times.Once());
    }

    [Fact(DisplayName =
        "When K is negative, then it is treated as 0 with a Warning starting 'X post budget' and posting follows the full cap, because a garbage setting must never shrink or widen the budget.")]
    public async Task negative_reserve_is_treated_as_zero_with_a_warning()
    {
        // Arrange
        UseOptions(reserve: -4);
        var items = Items(12);
        SetupPodcasts(items);
        var sut = _mocker.CreateInstance<Tweeter>();

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        _posted.Should().Equal(items.Take(10));
        _capsRequested.Should().OnlyContain(cap => cap == 10);
        VerifyLog(LogLevel.Warning, Tweeter.BudgetLogPrefix, Times.Once());
    }
}
