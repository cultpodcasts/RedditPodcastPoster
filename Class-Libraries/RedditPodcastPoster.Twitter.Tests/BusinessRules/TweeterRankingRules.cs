using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Cloudflare.Models;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.SocialPosting.Episodes;
using RedditPodcastPoster.Twitter.Configuration;
using RedditPodcastPoster.Twitter.Models;
using RedditPodcastPoster.Twitter.Posters;
using RedditPodcastPoster.UrlShortening.Services;

namespace RedditPodcastPoster.Twitter.Tests.BusinessRules;

/// <summary>
/// How <see cref="Tweeter"/> consumes the ranker (#1947 / #1989): one ranked list of podcast episodes and catalogue
/// playables, with the per-run caps and the #1203 daily spend guard still deciding whether a post goes out.
/// </summary>
public class TweeterRankingRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<PodcastEpisode> _posted = [];

    public TweeterRankingRules()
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
            .ReturnsAsync(Array.Empty<PodcastEpisode>());
        _mocker.GetMock<ICataloguePlayableSocialPosts>()
            .Setup(x => x.GetUntweeted())
            .ReturnsAsync(Array.Empty<PodcastEpisode>());
        _mocker.GetMock<IXPostRankingInputs>()
            .Setup(x => x.GetHeroEpisodeIds()).ReturnsAsync(new HashSet<Guid>());
        _mocker.GetMock<IXPostRankingInputs>()
            .Setup(x => x.GetCuratorRanks()).ReturnsAsync(new Dictionary<Guid, int>());
    }

    private void UseOptions(int maxPosts = 10) =>
        _mocker.Use(Options.Create(new TwitterOptions { MaxPosts = maxPosts }));

    private PodcastEpisode Item(int hoursAgo, string? contentKind = null)
    {
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisode(podcast,
            e => e.ReleaseUtc = DomainTestFixture.UtcToday.AddHours(-hoursAgo));
        return new PodcastEpisode(podcast, episode) { ContentKind = contentKind };
    }

    private PodcastEpisode Film(int hoursAgo) => Item(hoursAgo, nameof(ContentKind.Film));

    private void SetupPodcasts(params PodcastEpisode[] items) =>
        _mocker.GetMock<IPodcastEpisodeProvider>()
            .Setup(x => x.GetUntweetedPodcastEpisodes(It.IsAny<bool>(), It.IsAny<IReadOnlyList<PodcastEpisode>?>()))
            .ReturnsAsync(items);

    private void SetupCatalogue(params PodcastEpisode[] items) =>
        _mocker.GetMock<ICataloguePlayableSocialPosts>().Setup(x => x.GetUntweeted()).ReturnsAsync(items);

    private void SetupInputs(IReadOnlySet<Guid>? heroes = null, IReadOnlyDictionary<Guid, int>? order = null)
    {
        var inputs = _mocker.GetMock<IXPostRankingInputs>();
        inputs.Setup(x => x.GetHeroEpisodeIds()).ReturnsAsync(heroes ?? new HashSet<Guid>());
        inputs.Setup(x => x.GetCuratorRanks()).ReturnsAsync(order ?? new Dictionary<Guid, int>());
    }

    private static bool LogStateContains(object? state, string fragment) =>
        state != null && (state.ToString() ?? string.Empty).Contains(fragment, StringComparison.Ordinal);

    private void VerifyWarningContaining(string fragment) =>
        _mocker.GetMock<ILogger<Tweeter>>().Verify(
            x => x.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) => LogStateContains(state, fragment)),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.AtLeastOnce);

    [Fact(DisplayName =
        "When only podcast episodes are waiting and there is no hero or curator input, then they are tweeted newest release first, because that is the order the providers produce today (characterisation).")]
    public async Task podcast_only_run_keeps_todays_newest_first_order()
    {
        // Arrange
        UseOptions();
        var newest = Item(1);
        var middle = Item(5);
        var oldest = Item(9);
        SetupPodcasts(newest, middle, oldest);
        var sut = _mocker.CreateInstance<Tweeter>();

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        _posted.Should().Equal(newest, middle, oldest);
    }

    [Fact(DisplayName =
        "When podcast episodes and catalogue items are both waiting, then they are tweeted as one list newest release first, so a newer catalogue item goes before an older podcast episode, because podcasts and catalogue are ranked together (D5).")]
    public async Task podcasts_and_catalogue_are_ranked_together()
    {
        // Arrange
        UseOptions();
        var podcastNew = Item(1);
        var podcastOld = Item(9);
        var film = Film(5);
        SetupPodcasts(podcastNew, podcastOld);
        SetupCatalogue(film);
        var sut = _mocker.CreateInstance<Tweeter>();

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        _posted.Should().Equal(podcastNew, film, podcastOld);
    }

    [Fact(DisplayName =
        "When the hero list names an eligible item, then it is tweeted before newer items and before a curator-ordered item, because hero comes before curator order and recency (D1).")]
    public async Task hero_is_tweeted_first()
    {
        // Arrange
        UseOptions();
        var newest = Item(1);
        var curatorFirst = Item(6);
        var hero = Film(20);
        SetupPodcasts(newest, curatorFirst);
        SetupCatalogue(hero);
        SetupInputs(
            new HashSet<Guid> { hero.Episode.Id },
            new Dictionary<Guid, int> { [curatorFirst.Episode.Id] = 1 });
        var sut = _mocker.CreateInstance<Tweeter>();

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        _posted.Should().Equal(hero, curatorFirst, newest);
    }

    [Fact(DisplayName =
        "When the hero list and curator order name items neither provider returned, then none of them is tweeted, because ranking never widens eligibility (podcast and catalogue filters stay the only source).")]
    public async Task ranking_inputs_never_add_ineligible_items()
    {
        // Arrange
        UseOptions();
        var eligible = Item(3);
        var ineligibleHero = Item(1);
        var ineligibleOrdered = Film(2);
        SetupPodcasts(eligible);
        SetupInputs(
            new HashSet<Guid> { ineligibleHero.Episode.Id },
            new Dictionary<Guid, int> { [ineligibleOrdered.Episode.Id] = 1 });
        var sut = _mocker.CreateInstance<Tweeter>();

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        _posted.Should().Equal(eligible);
    }

    [Fact(DisplayName =
        "When the daily URL-post cap leaves room for one post, then only the top-ranked hero is tweeted and the run stops at the guard's refusal, because the daily spend guard still decides whether a post goes out (#1203).")]
    public async Task guard_still_refuses_beyond_the_cap_for_ranked_items()
    {
        // Arrange
        UseOptions();
        var newest = Item(1);
        var hero = Item(20);
        SetupPodcasts(newest, hero);
        SetupInputs(new HashSet<Guid> { hero.Episode.Id });
        _mocker.GetMock<IXDailyPostSpendStore>()
            .SetupSequence(x => x.TryReserveAsync(It.IsAny<DateOnly>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true)
            .ReturnsAsync(false);
        var sut = _mocker.CreateInstance<Tweeter>();

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        _posted.Should().Equal(hero);
        _mocker.GetMock<IXDailyPostSpendStore>().Verify(
            x => x.TryReserveAsync(It.IsAny<DateOnly>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Exactly(2));
        VerifyWarningContaining(Tweeter.DailySpendGuardLogPrefix);
    }

    [Fact(DisplayName =
        "When the curator order cannot be read, then a Warning with the 'X post ranking' prefix is logged and the run still tweets by recency, because an unreadable order must not stop the run (spend is still guarded).")]
    public async Task unreadable_curator_order_does_not_stop_the_run()
    {
        // Arrange
        UseOptions();
        var newest = Item(1);
        var older = Item(8);
        SetupPodcasts(older, newest);
        var inputs = _mocker.GetMock<IXPostRankingInputs>();
        inputs.Setup(x => x.GetHeroEpisodeIds()).ReturnsAsync(new HashSet<Guid>());
        inputs.Setup(x => x.GetCuratorRanks()).ThrowsAsync(new InvalidOperationException(_fixture.Create<string>()));
        var sut = _mocker.CreateInstance<Tweeter>();

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        _posted.Should().Equal(newest, older);
        VerifyWarningContaining(Tweeter.RankingInputsLogPrefix);
    }

    [Fact(DisplayName =
        "When the hero list cannot be read, then a Warning with the 'X post ranking' prefix is logged and the run still tweets with the curator order applied, because unreadable heroes are treated as no heroes and must not stop the run.")]
    public async Task unreadable_hero_list_does_not_stop_the_run()
    {
        // Arrange
        UseOptions();
        var newest = Item(1);
        var curatorFirst = Item(8);
        SetupPodcasts(newest, curatorFirst);
        var inputs = _mocker.GetMock<IXPostRankingInputs>();
        inputs.Setup(x => x.GetHeroEpisodeIds()).ThrowsAsync(new InvalidOperationException(_fixture.Create<string>()));
        inputs.Setup(x => x.GetCuratorRanks())
            .ReturnsAsync(new Dictionary<Guid, int> { [curatorFirst.Episode.Id] = 1 });
        var sut = _mocker.CreateInstance<Tweeter>();

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        _posted.Should().Equal(curatorFirst, newest);
        VerifyWarningContaining(Tweeter.RankingInputsLogPrefix);
    }

    [Fact(DisplayName =
        "When reading the catalogue candidates fails, then the podcast episodes are still tweeted, because a catalogue read failure must not stop podcast posting (unchanged from today).")]
    public async Task catalogue_read_failure_still_posts_podcasts()
    {
        // Arrange
        UseOptions();
        var podcastItem = Item(2);
        SetupPodcasts(podcastItem);
        _mocker.GetMock<ICataloguePlayableSocialPosts>()
            .Setup(x => x.GetUntweeted())
            .ThrowsAsync(new InvalidOperationException(_fixture.Create<string>()));
        var sut = _mocker.CreateInstance<Tweeter>();

        // Act
        await sut.Tweet(youTubeRefreshed: true);

        // Assert
        _posted.Should().Equal(podcastItem);
    }
}
