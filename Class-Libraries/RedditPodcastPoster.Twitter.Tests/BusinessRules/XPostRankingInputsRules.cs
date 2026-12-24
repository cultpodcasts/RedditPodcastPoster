using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Cloudflare.Models;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Social;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Heroes;
using RedditPodcastPoster.SocialPosting.Episodes;
using RedditPodcastPoster.Twitter.Configuration;
using RedditPodcastPoster.Twitter.Models;
using RedditPodcastPoster.Twitter.Posters;
using RedditPodcastPoster.UrlShortening.Services;

namespace RedditPodcastPoster.Twitter.Tests.BusinessRules;

/// <summary>
/// The hero read (#1991) and saved curator order (#2032) behind <see cref="IXPostRankingInputs"/> and how the Tweeter uses them.
/// </summary>
public class XPostRankingInputsRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly Mock<ILogger<XPostRankingInputs>> _inputsLogger = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<PodcastEpisode> _posted = [];

    private XPostRankingInputs Inputs(params IHeroEpisodeReader[] readers) =>
        new(readers, [], _inputsLogger.Object);

    private static bool HasRankingPrefix(object? state) =>
        state != null && (state.ToString() ?? string.Empty).StartsWith(Tweeter.RankingInputsLogPrefix, StringComparison.Ordinal);

    private void VerifyRankingWarning(Times times) =>
        _inputsLogger.Verify(
            x => x.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) => HasRankingPrefix(state)),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            times);

    private PodcastEpisode Item(int hoursAgo)
    {
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisode(podcast,
            e => e.ReleaseUtc = DomainTestFixture.UtcToday.AddHours(-hoursAgo));
        return new PodcastEpisode(podcast, episode);
    }

    private Tweeter TweeterWith(IXPostRankingInputs inputs, params PodcastEpisode[] eligible)
    {
        _mocker.GetMock<IXDailyPostSpendStore>()
            .Setup(x => x.TryReserveAsync(It.IsAny<DateOnly>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _mocker.GetMock<IShortnerService>()
            .Setup(x => x.Write(It.IsAny<PodcastEpisode>(), It.IsAny<bool>()))
            .ReturnsAsync(() => new WriteResult(true, _fixture.Create<Uri>()));
        _mocker.GetMock<ITweetPoster>()
            .Setup(x => x.PostTweet(It.IsAny<PodcastEpisode>(), It.IsAny<Uri?>(), It.IsAny<bool>()))
            .Callback<PodcastEpisode, Uri?, bool>((item, _, _) => _posted.Add(item))
            .ReturnsAsync(new PostTweetResponse(TweetSendStatus.Sent));
        _mocker.GetMock<IPodcastEpisodeProvider>()
            .Setup(x => x.GetUntweetedPodcastEpisodes(It.IsAny<bool>(), It.IsAny<IReadOnlyList<PodcastEpisode>?>()))
            .ReturnsAsync(eligible);
        _mocker.GetMock<ICataloguePlayableSocialPosts>()
            .Setup(x => x.GetUntweeted())
            .ReturnsAsync(Array.Empty<PodcastEpisode>());
        _mocker.Use(Options.Create(new TwitterOptions { MaxPosts = 10 }));
        _mocker.Use(inputs);
        return _mocker.CreateInstance<Tweeter>();
    }

    [Fact(DisplayName =
        "When the hero reader returns episode ids, then they are the hero list, because the ranker is given exactly what the edge hero list holds.")]
    public async Task reader_ids_become_the_hero_list()
    {
        // Arrange
        var ids = new[] { _fixture.Create<Guid>(), _fixture.Create<Guid>() };
        var reader = _mocker.GetMock<IHeroEpisodeReader>();
        reader.Setup(x => x.GetHeroEpisodeIds(It.IsAny<CancellationToken>())).ReturnsAsync(ids);

        // Act
        var heroes = await Inputs(reader.Object).GetHeroEpisodeIds();

        // Assert
        heroes.Should().BeEquivalentTo(ids);
        VerifyRankingWarning(Times.Never());
    }

    [Fact(DisplayName =
        "When no hero reader is registered (a host without the edge API client), then there are no heroes and nothing is logged, because ranking falls back to today's recency order.")]
    public async Task no_reader_means_no_heroes()
    {
        // Arrange
        var sut = Inputs();

        // Act
        var heroes = await sut.GetHeroEpisodeIds();

        // Assert
        heroes.Should().BeEmpty();
        VerifyRankingWarning(Times.Never());
    }

    [Fact(DisplayName =
        "When the hero read fails or times out, then the hero list is empty and a Warning with the 'X post ranking' prefix is logged, because an unreadable hero list is treated as no heroes and must not stop the run.")]
    public async Task failed_or_timed_out_read_is_empty_with_warning()
    {
        // Arrange
        var failing = _mocker.GetMock<IHeroEpisodeReader>();
        failing.SetupSequence(x => x.GetHeroEpisodeIds(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException(_fixture.Create<string>()))
            .ThrowsAsync(new TaskCanceledException());
        var sut = Inputs(failing.Object);

        // Act
        var afterFailure = await sut.GetHeroEpisodeIds();
        var afterTimeout = await sut.GetHeroEpisodeIds();

        // Assert
        afterFailure.Should().BeEmpty();
        afterTimeout.Should().BeEmpty();
        VerifyRankingWarning(Times.Exactly(2));
    }

    private XPostRankingInputs OrderInputs(IXPostCuratorOrderStore store, params IHeroEpisodeReader[] readers) =>
        new(readers, [store], _inputsLogger.Object);

    private static XPostCuratorOrder SavedOrder(params PodcastEpisode[] items) => new()
    {
        Items = items.Select((x, i) => new XPostCuratorOrderItem { Id = x.Episode.Id, Rank = i }).ToList()
    };

    private IXPostCuratorOrderStore Store(XPostCuratorOrder? order)
    {
        var store = _mocker.GetMock<IXPostCuratorOrderStore>();
        store.Setup(x => x.Get(It.IsAny<CancellationToken>())).ReturnsAsync(order);
        return store.Object;
    }

    [Fact(DisplayName =
        "When the curator has saved a posting order, then the Tweeter posts those items in the saved order ahead of items released after it was saved, because the saved order drives posting and new releases go behind it.")]
    public async Task saved_order_drives_posting_and_new_releases_go_behind()
    {
        // Arrange
        var newRelease = Item(1);
        var first = Item(30);
        var second = Item(6);
        var sut = TweeterWith(OrderInputs(Store(SavedOrder(first, second))), newRelease, second, first);

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        _posted.Should().Equal(first, second, newRelease);
    }

    [Fact(DisplayName =
        "When a hero sits low in the saved order, then it still posts first, because a featured episode jumps to the front of the posting queue.")]
    public async Task hero_outranks_the_saved_order()
    {
        // Arrange
        var first = Item(1);
        var hero = Item(30);
        var reader = _mocker.GetMock<IHeroEpisodeReader>();
        reader.Setup(x => x.GetHeroEpisodeIds(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { hero.Episode.Id });
        var sut = TweeterWith(OrderInputs(Store(SavedOrder(first, hero)), reader.Object), first, hero);

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        _posted.Should().Equal(hero, first);
    }

    [Fact(DisplayName =
        "When the saved order names an item that is no longer eligible, then it is skipped and the rest keep their order, because a saved order never widens eligibility.")]
    public async Task ineligible_saved_item_is_skipped()
    {
        // Arrange
        var gone = Item(2);
        var newest = Item(1);
        var chosen = Item(20);
        var sut = TweeterWith(OrderInputs(Store(SavedOrder(gone, chosen))), newest, chosen);

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        _posted.Should().Equal(chosen, newest);
    }

    [Fact(DisplayName =
        "When no order has been saved, then the curator ranks are empty, because posting follows the default ranking.")]
    public async Task nothing_saved_means_default_ranking()
    {
        // Arrange
        var sut = OrderInputs(Store(null));

        // Act
        var ranks = await sut.GetCuratorRanks();

        // Assert
        ranks.Should().BeEmpty();
        VerifyRankingWarning(Times.Never());
    }

    [Fact(DisplayName =
        "When a host has no saved-order store, then the curator ranks are empty and nothing is logged, because posting follows the default ranking.")]
    public async Task no_store_means_default_ranking()
    {
        // Arrange
        var sut = Inputs();

        // Act
        var ranks = await sut.GetCuratorRanks();

        // Assert
        ranks.Should().BeEmpty();
        VerifyRankingWarning(Times.Never());
    }

    [Fact(DisplayName =
        "When reading the saved order fails or times out, then the ranks are empty and a Warning with the 'X post ranking' prefix is logged, because an unreadable order falls back to the default ranking and must not stop the run.")]
    public async Task failed_order_read_is_empty_with_warning()
    {
        // Arrange
        var store = _mocker.GetMock<IXPostCuratorOrderStore>();
        store.SetupSequence(x => x.Get(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException(_fixture.Create<string>()))
            .ThrowsAsync(new TaskCanceledException());
        var sut = OrderInputs(store.Object);

        // Act
        var afterFailure = await sut.GetCuratorRanks();
        var afterTimeout = await sut.GetCuratorRanks();

        // Assert
        afterFailure.Should().BeEmpty();
        afterTimeout.Should().BeEmpty();
        VerifyRankingWarning(Times.Exactly(2));
    }

    [Fact(DisplayName =
        "When the hero list names an eligible item, then the Tweeter tweets it before newer items, because heroes rank first (D1) once the hero list is readable.")]
    public async Task tweeter_posts_the_hero_first()
    {
        // Arrange
        var newest = Item(1);
        var hero = Item(30);
        var reader = _mocker.GetMock<IHeroEpisodeReader>();
        reader.Setup(x => x.GetHeroEpisodeIds(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { hero.Episode.Id });
        var sut = TweeterWith(Inputs(reader.Object), newest, hero);

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        _posted.Should().Equal(hero, newest);
    }

    [Fact(DisplayName =
        "When the hero list names an id that is not among the eligible items, then it is ignored and nothing extra is tweeted, because a hero never widens eligibility.")]
    public async Task ineligible_hero_id_is_ignored()
    {
        // Arrange
        var newest = Item(1);
        var older = Item(6);
        var reader = _mocker.GetMock<IHeroEpisodeReader>();
        reader.Setup(x => x.GetHeroEpisodeIds(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { _fixture.Create<Guid>() });
        var sut = TweeterWith(Inputs(reader.Object), older, newest);

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        _posted.Should().Equal(newest, older);
    }

    [Fact(DisplayName =
        "When the hero read throws, then the Tweeter still tweets every eligible item newest first, because an unreadable hero list equals no heroes and never stops the run.")]
    public async Task unreadable_hero_list_equals_no_heroes_in_the_tweeter()
    {
        // Arrange
        var newest = Item(1);
        var older = Item(6);
        var reader = _mocker.GetMock<IHeroEpisodeReader>();
        reader.Setup(x => x.GetHeroEpisodeIds(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException(_fixture.Create<string>()));
        var sut = TweeterWith(Inputs(reader.Object), older, newest);

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        _posted.Should().Equal(newest, older);
        VerifyRankingWarning(Times.Once());
    }
}
