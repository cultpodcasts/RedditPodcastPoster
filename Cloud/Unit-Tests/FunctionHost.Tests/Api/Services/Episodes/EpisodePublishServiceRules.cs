using Api.Models;
using Api.Resolvers;
using Api.Services.Episodes;
using EpisodePublishResponse = Api.Dtos.EpisodePublishResponse;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Twitter.Configuration;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Bluesky.Models;
using RedditPodcastPoster.Bluesky.Posters;
using RedditPodcastPoster.Cloudflare.Models;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.SocialPosting.Episodes;
using RedditPodcastPoster.Twitter.Models;
using RedditPodcastPoster.Twitter.Posters;
using RedditPodcastPoster.UrlShortening.Extensions;
using RedditPodcastPoster.UrlShortening.Services;
using Xunit;
using Episode = RedditPodcastPoster.Models.Episodes.Episode;
using Podcast = RedditPodcastPoster.Models.Podcasts.Podcast;

namespace FunctionHost.Tests.Api.Services.Episodes;

/// <summary>
/// Curator POST /episode/publish and kind-scoped POST /film|newsreport|tvshowepisode/{id}/publish.
/// </summary>
public class EpisodePublishServiceRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private PodcastEpisodeResolverResponse _podcastResolved =
        new(null, null, PodcastEpisodeResolveState.EpisodeNotFound);
    private CataloguePlayableResolution? _catalogueResolved;
    private CataloguePlayableResolution? _kindCatalogueResolved;
    private Episode? _savedEpisode;
    private PodcastEpisode? _tweeted;
    private Uri? _tweetedUrl;
    private PodcastEpisode? _blueskyPosted;
    private Uri? _blueskyPostedUrl;
    private PodcastEpisode? _clearedCatalogue;
    private PodcastEpisode? _markTweetedItem;
    private string? _markTweetedPost;
    private int _markTweetedCalls;
    private bool _episodeSaveCalled;
    private bool _shortnerWriteCalled;
    private int _threeWayCatalogueResolveCalls;
    private int _kindCatalogueResolveCalls;
    private Exception? _markTweetedFailure;

    public EpisodePublishServiceRules()
    {
        _mocker.Use(NullLogger<EpisodePublishService>.Instance);
        _mocker.GetMock<IPodcastEpisodeResolver>()
            .Setup(r => r.ResolvePodcast(It.IsAny<PodcastEpisodeResolverRequest>(), It.IsAny<string>()))
            .ReturnsAsync(() => _podcastResolved);
        _mocker.GetMock<ICataloguePlayableResolver>()
            .Setup(r => r.Resolve(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback(() => _threeWayCatalogueResolveCalls++)
            .ReturnsAsync(() => _catalogueResolved);
        _mocker.GetMock<ICataloguePlayableResolver>()
            .Setup(r => r.Resolve(It.IsAny<Guid>(), It.IsAny<ContentKind>(), It.IsAny<CancellationToken>()))
            .Callback(() => _kindCatalogueResolveCalls++)
            .ReturnsAsync(() => _kindCatalogueResolved ?? _catalogueResolved);
        _mocker.GetMock<IEpisodeRepository>()
            .Setup(r => r.Save(It.IsAny<Episode>()))
            .Callback<Episode>(episode =>
            {
                _episodeSaveCalled = true;
                _savedEpisode = episode;
            })
            .Returns(Task.CompletedTask);
        _mocker.GetMock<IShortnerService>()
            .Setup(s => s.Write(It.IsAny<PodcastEpisode>(), It.IsAny<bool>()))
            .Callback(() => _shortnerWriteCalled = true)
            .ReturnsAsync(new WriteResult(true, new Uri("https://cultpodcasts.com/e/x"), false));
        _mocker.GetMock<ITweetPoster>()
            .Setup(p => p.PostTweet(It.IsAny<PodcastEpisode>(), It.IsAny<Uri?>(), It.IsAny<bool>()))
            .Callback<PodcastEpisode, Uri?, bool>((pe, url, _) =>
            {
                _tweeted = pe;
                _tweetedUrl = url;
            })
            .ReturnsAsync(new PostTweetResponse(TweetSendStatus.Sent, TweetId: "tw1"));
        _mocker.GetMock<IBlueskyPoster>()
            .Setup(p => p.Post(It.IsAny<PodcastEpisode>(), It.IsAny<Uri?>(), It.IsAny<bool>()))
            .Callback<PodcastEpisode, Uri?, bool>((pe, url, _) =>
            {
                _blueskyPosted = pe;
                _blueskyPostedUrl = url;
            })
            .ReturnsAsync(BlueskySendStatus.Success);
        _mocker.GetMock<ICataloguePlayableSocialPosts>()
            .Setup(p => p.ClearIgnoredAndRemoved(It.IsAny<PodcastEpisode>()))
            .Callback<PodcastEpisode>(pe => _clearedCatalogue = pe)
            .Returns(Task.CompletedTask);
        _mocker.GetMock<ICataloguePlayableSocialPosts>()
            .Setup(p => p.MarkTweeted(It.IsAny<PodcastEpisode>(), It.IsAny<string?>()))
            .Callback<PodcastEpisode, string?>((pe, tweetPost) =>
            {
                _markTweetedCalls++;
                _markTweetedItem = pe;
                _markTweetedPost = tweetPost;
                if (_markTweetedFailure != null)
                {
                    throw _markTweetedFailure;
                }
            })
            .Returns(Task.CompletedTask);
        // The real sender of posts by hand, over the mocked ITweetPoster; the day has room unless a test says not.
        _mocker.GetMock<IXDailyPostSpendStore>()
            .Setup(s => s.TryReserveAsync(It.IsAny<DateOnly>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _mocker.Use<TimeProvider>(TimeProvider.System);
        _mocker.Use(Options.Create(new TwitterOptions()));
        _mocker.Use(NullLogger<ManualTweetPoster>.Instance);
        _mocker.Use<IManualTweetPoster>(_mocker.CreateInstance<ManualTweetPoster>());
    }

    public static TheoryData<ContentKind> CataloguePublishKinds() =>
        new()
        {
            ContentKind.Film,
            ContentKind.NewsReport,
            ContentKind.TvShowEpisode
        };

    [Fact(DisplayName =
        "When publishing a podcast episode tweet succeeds, then shorten via the shortener and save the episode document, because ignored/removed unblock and tweet state live on the episode container.")]
    public async Task podcast_tweet_success_saves_episode()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcastResolved = new PodcastEpisodeResolverResponse(episode, podcast, PodcastEpisodeResolveState.Resolved);
        var sut = _mocker.CreateInstance<EpisodePublishService>();

        // Act
        var result = await sut.PublishAsync(
            new EpisodePublishRequestWrapper(podcast.Id, episode.Id, new EpisodePublishRequest { Tweet = true }),
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(EpisodePublishStatus.Ok);
        result.Outcome!.Tweeted.Should().BeTrue();
        _shortnerWriteCalled.Should().BeTrue();
        _episodeSaveCalled.Should().BeTrue();
        _savedEpisode.Should().BeSameAs(episode);
        _tweeted.Should().NotBeNull();
        _tweeted!.IsCataloguePlayable.Should().BeFalse();
        _tweetedUrl.Should().Be(new Uri("https://cultpodcasts.com/e/x"));
        _clearedCatalogue.Should().BeNull();
    }

    [Theory(DisplayName =
        "When a publish with the Tweet flag says nothing about the daily limit, or says the post counts, then the X post counts towards it; only an explicit 'does not count' leaves the day's count alone.")]
    [InlineData(null, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task tweet_counts_unless_told_otherwise(bool? countsTowardsDailyLimit, int reservations)
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcastResolved = new PodcastEpisodeResolverResponse(episode, podcast, PodcastEpisodeResolveState.Resolved);
        var spend = _mocker.GetMock<IXDailyPostSpendStore>();
        var sut = _mocker.CreateInstance<EpisodePublishService>();

        // Act
        var result = await sut.PublishAsync(
            new EpisodePublishRequestWrapper(podcast.Id, episode.Id,
                new EpisodePublishRequest { Tweet = true, CountsTowardsDailyLimit = countsTowardsDailyLimit }),
            CancellationToken.None);

        // Assert
        result.Outcome!.Tweeted.Should().BeTrue();
        spend.Verify(s => s.TryReserveAsync(It.IsAny<DateOnly>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Exactly(reservations));
    }

    [Fact(DisplayName =
        "When a counted publish finds the daily X limit spent, then nothing is sent to X, the item is not saved as tweeted and the response says why.")]
    public async Task counted_tweet_at_the_cap_is_refused_with_a_reason()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcastResolved = new PodcastEpisodeResolverResponse(episode, podcast, PodcastEpisodeResolveState.Resolved);
        _mocker.GetMock<IXDailyPostSpendStore>()
            .Setup(s => s.TryReserveAsync(It.IsAny<DateOnly>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        var sut = _mocker.CreateInstance<EpisodePublishService>();

        // Act
        var result = await sut.PublishAsync(
            new EpisodePublishRequestWrapper(podcast.Id, episode.Id, new EpisodePublishRequest { Tweet = true }),
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(EpisodePublishStatus.BadRequest);
        result.Outcome!.Tweeted.Should().BeFalse();
        result.Outcome.TweetFailureReason.Should().Be(EpisodePublishResponse.TweetFailureDailyLimitSpent);
        result.Outcome.Message.Should().Be(EpisodePublishService.DailyLimitSpentMessage);
        _tweeted.Should().BeNull();
        _episodeSaveCalled.Should().BeFalse();
    }

    [Theory(DisplayName =
        "When X holds the content already (duplicate refused) or accepted it but the save failed, then the publish outcome reports Tweeted=true without a failed-tweet payload, because the content is on X and Tweeted=false would invite a double post (#1205).")]
    [InlineData(TweetSendStatus.DuplicateForbidden)]
    [InlineData(TweetSendStatus.SentNotSaved)]
    public async Task content_already_on_x_reports_tweeted(TweetSendStatus status)
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcastResolved = new PodcastEpisodeResolverResponse(episode, podcast, PodcastEpisodeResolveState.Resolved);
        var tweetId = _fixture.Create<string>();
        _mocker.GetMock<ITweetPoster>()
            .Setup(p => p.PostTweet(It.IsAny<PodcastEpisode>(), It.IsAny<Uri?>(), It.IsAny<bool>()))
            .ReturnsAsync(new PostTweetResponse(status, _fixture.Create<string>(), tweetId));
        var sut = _mocker.CreateInstance<EpisodePublishService>();

        // Act
        var result = await sut.PublishAsync(
            new EpisodePublishRequestWrapper(podcast.Id, episode.Id, new EpisodePublishRequest { Tweet = true }),
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(EpisodePublishStatus.Ok);
        result.Outcome!.Tweeted.Should().BeTrue();
        result.Outcome.FailedTweetContent.Should().BeNull();
        result.Outcome.Message.Should().BeNull();
    }

    [Fact(DisplayName =
        "When a film tweet is accepted by X but the poster could not MarkTweeted, then publish retries MarkTweeted with the tweet id and reports Tweeted=true with no Message, because catalogue kinds have no trailing episode Save recovery (#1205).")]
    public async Task catalogue_sent_not_saved_retries_mark_tweeted()
    {
        // Arrange
        var film = CreateFilm();
        var projection = CatalogueParentKindMapper.ToPostProjection(film);
        _catalogueResolved = new CataloguePlayableResolution(
            ContentKind.Film, projection, null, null, film.Name.Trim(), Removed: false);
        var tweetId = _fixture.Create<string>();
        _mocker.GetMock<ITweetPoster>()
            .Setup(p => p.PostTweet(It.IsAny<PodcastEpisode>(), It.IsAny<Uri?>(), It.IsAny<bool>()))
            .Callback<PodcastEpisode, Uri?, bool>((pe, url, _) =>
            {
                _tweeted = pe;
                _tweetedUrl = url;
            })
            .ReturnsAsync(new PostTweetResponse(TweetSendStatus.SentNotSaved, _fixture.Create<string>(), tweetId));
        var sut = _mocker.CreateInstance<EpisodePublishService>();

        // Act
        var result = await sut.PublishAsync(
            new EpisodePublishRequestWrapper(null, film.Id, new EpisodePublishRequest { Tweet = true }),
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(EpisodePublishStatus.Ok);
        result.Outcome!.Tweeted.Should().BeTrue();
        result.Outcome.Message.Should().BeNull();
        _markTweetedCalls.Should().Be(1);
        _markTweetedItem.Should().NotBeNull();
        _markTweetedItem!.Episode.Id.Should().Be(film.Id);
        _markTweetedPost.Should().Be(tweetId);
        _episodeSaveCalled.Should().BeFalse();
    }

    [Fact(DisplayName =
        "When a film tweet is accepted by X and publish-path MarkTweeted recovery also fails, then Tweeted stays true and Message tells ops to set TweetPost before the next hourly run, because Cosmos remaining untweeted would double-post (#1205).")]
    public async Task catalogue_sent_not_saved_recovery_failure_sets_message()
    {
        // Arrange
        var film = CreateFilm();
        var projection = CatalogueParentKindMapper.ToPostProjection(film);
        _catalogueResolved = new CataloguePlayableResolution(
            ContentKind.Film, projection, null, null, film.Name.Trim(), Removed: false);
        _markTweetedFailure = new InvalidOperationException(_fixture.Create<string>());
        var tweetId = _fixture.Create<string>();
        _mocker.GetMock<ITweetPoster>()
            .Setup(p => p.PostTweet(It.IsAny<PodcastEpisode>(), It.IsAny<Uri?>(), It.IsAny<bool>()))
            .ReturnsAsync(new PostTweetResponse(TweetSendStatus.SentNotSaved, _fixture.Create<string>(), tweetId));
        var sut = _mocker.CreateInstance<EpisodePublishService>();

        // Act
        var result = await sut.PublishAsync(
            new EpisodePublishRequestWrapper(null, film.Id, new EpisodePublishRequest { Tweet = true }),
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(EpisodePublishStatus.Ok);
        result.Outcome!.Tweeted.Should().BeTrue();
        result.Outcome.Message.Should().Be(EpisodePublishService.SentNotSavedMessage);
        _markTweetedCalls.Should().Be(1);
        _episodeSaveCalled.Should().BeFalse();
    }

    [Theory(DisplayName =
        "When X does not take the post (failed, rate-limited, credentials, 5xx or timeout), then the publish outcome reports Tweeted=false with the failed tweet content and no usage-capped reason, because those failures are not an X credits problem.")]
    [InlineData(TweetSendStatus.Failed)]
    [InlineData(TweetSendStatus.TooManyRequests)]
    [InlineData(TweetSendStatus.AuthenticationFailed)]
    [InlineData(TweetSendStatus.ServerError)]
    [InlineData(TweetSendStatus.Timeout)]
    public async Task post_not_taken_by_x_reports_not_tweeted(TweetSendStatus status)
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcastResolved = new PodcastEpisodeResolverResponse(episode, podcast, PodcastEpisodeResolveState.Resolved);
        var tweetContent = _fixture.Create<string>();
        _mocker.GetMock<ITweetPoster>()
            .Setup(p => p.PostTweet(It.IsAny<PodcastEpisode>(), It.IsAny<Uri?>(), It.IsAny<bool>()))
            .ReturnsAsync(new PostTweetResponse(status, tweetContent));
        var sut = _mocker.CreateInstance<EpisodePublishService>();

        // Act
        var result = await sut.PublishAsync(
            new EpisodePublishRequestWrapper(podcast.Id, episode.Id, new EpisodePublishRequest { Tweet = true }),
            CancellationToken.None);

        // Assert
        result.Outcome!.Tweeted.Should().BeFalse();
        result.Outcome.FailedTweetContent.Should().Be(tweetContent);
        result.Outcome.TweetFailureReason.Should().BeNull();
    }

    [Fact(DisplayName =
        "When X returns PaymentRequired (credits depleted), then the publish outcome reports Tweeted=false with the failed tweet content and tweetFailureReason usage-capped, because the Manual Tweet dialog must show the X console link (website#744).")]
    public async Task payment_required_reports_usage_capped_reason()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        _podcastResolved = new PodcastEpisodeResolverResponse(episode, podcast, PodcastEpisodeResolveState.Resolved);
        var tweetContent = _fixture.Create<string>();
        _mocker.GetMock<ITweetPoster>()
            .Setup(p => p.PostTweet(It.IsAny<PodcastEpisode>(), It.IsAny<Uri?>(), It.IsAny<bool>()))
            .ReturnsAsync(new PostTweetResponse(TweetSendStatus.PaymentRequired, tweetContent));
        var sut = _mocker.CreateInstance<EpisodePublishService>();

        // Act
        var result = await sut.PublishAsync(
            new EpisodePublishRequestWrapper(podcast.Id, episode.Id, new EpisodePublishRequest { Tweet = true }),
            CancellationToken.None);

        // Assert
        result.Outcome!.Tweeted.Should().BeFalse();
        result.Outcome.FailedTweetContent.Should().Be(tweetContent);
        result.Outcome.TweetFailureReason.Should().Be(EpisodePublishResponse.TweetFailureUsageCapped);
    }

    [Theory(DisplayName =
        "When a curator publishes an episode held for approval (awaiting approval or rejected), then it is refused as a bad request with an approve-it-first message: nothing is posted, no short link is made and it stays removed and unsaved (#1484).")]
    [InlineData(ApprovalStatus.AwaitingApproval)]
    [InlineData(ApprovalStatus.Rejected)]
    public async Task held_episode_is_not_published(ApprovalStatus status)
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        episode.ApprovalStatus = status;
        episode.Removed = true;
        _podcastResolved = new PodcastEpisodeResolverResponse(episode, podcast, PodcastEpisodeResolveState.Resolved);
        var sut = _mocker.CreateInstance<EpisodePublishService>();

        // Act
        var result = await sut.PublishAsync(
            new EpisodePublishRequestWrapper(podcast.Id, episode.Id,
                new EpisodePublishRequest { Post = true, Tweet = true, BlueskyPost = true }),
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(EpisodePublishStatus.BadRequest);
        result.Outcome!.Message.Should().Contain("approve it first");
        result.Outcome.Updated().Should().BeFalse();
        _shortnerWriteCalled.Should().BeFalse();
        _tweeted.Should().BeNull();
        _blueskyPosted.Should().BeNull();
        _episodeSaveCalled.Should().BeFalse();
        episode.Removed.Should().BeTrue();
        episode.ApprovalStatus.Should().Be(status);
    }

    [Fact(DisplayName =
        "When publishing a film tweet succeeds, then call the tweet poster with the catalogue site link and never save via the episode repository or shortener, because posters persist catalogue documents and film URLs are /film routes.")]
    public async Task film_tweet_success_does_not_save_episode()
    {
        // Arrange
        var film = CreateFilm();
        var projection = CatalogueParentKindMapper.ToPostProjection(film);
        var expectedUrl = CataloguePlayableSiteLink.For(projection);
        _catalogueResolved = new CataloguePlayableResolution(
            ContentKind.Film, projection, null, null, film.Name.Trim(), Removed: false);
        var sut = _mocker.CreateInstance<EpisodePublishService>();

        // Act
        var result = await sut.PublishAsync(
            new EpisodePublishRequestWrapper(null, film.Id, new EpisodePublishRequest { Tweet = true }),
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(EpisodePublishStatus.Ok);
        result.Outcome!.Tweeted.Should().BeTrue();
        result.Outcome.PodcastId.Should().Be(film.Id);
        _episodeSaveCalled.Should().BeFalse();
        _shortnerWriteCalled.Should().BeFalse();
        _tweeted.Should().NotBeNull();
        _tweeted!.IsCataloguePlayable.Should().BeTrue();
        _tweeted.ContentKind.Should().Be(nameof(ContentKind.Film));
        _tweetedUrl.Should().Be(expectedUrl);
        _clearedCatalogue.Should().BeNull();
    }

    [Fact(DisplayName =
        "When publishing a news report Bluesky post succeeds, then post the catalogue site link and never save via the episode repository or shortener, because the news report container owns post state and URLs are /news routes.")]
    public async Task news_bluesky_success_does_not_save_episode()
    {
        // Arrange
        var (organisation, report) = CreateNewsReport();
        var projection = CatalogueParentKindMapper.ToPostProjection(report, organisation);
        var expectedUrl = CataloguePlayableSiteLink.For(projection);
        _catalogueResolved = new CataloguePlayableResolution(
            ContentKind.NewsReport, projection, organisation.Id, organisation.Name, organisation.Name,
            Removed: false);
        var sut = _mocker.CreateInstance<EpisodePublishService>();

        // Act
        var result = await sut.PublishAsync(
            new EpisodePublishRequestWrapper(null, report.Id, new EpisodePublishRequest { BlueskyPost = true }),
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(EpisodePublishStatus.Ok);
        result.Outcome!.BlueskyPosted.Should().BeTrue();
        result.Outcome.PodcastId.Should().Be(organisation.Id);
        _episodeSaveCalled.Should().BeFalse();
        _shortnerWriteCalled.Should().BeFalse();
        _blueskyPosted.Should().NotBeNull();
        _blueskyPosted!.ContentKind.Should().Be(nameof(ContentKind.NewsReport));
        _blueskyPostedUrl.Should().Be(expectedUrl);
    }

    [Fact(DisplayName =
        "When publishing a TV show episode tweet succeeds, then post the catalogue site link and never save via the episode repository or shortener, because the TV episode container owns post state and URLs are /tv routes.")]
    public async Task tv_tweet_success_does_not_save_episode()
    {
        // Arrange
        var (show, tvEpisode) = CreateTvEpisode();
        var projection = CatalogueParentKindMapper.ToPostProjection(tvEpisode, show);
        var expectedUrl = CataloguePlayableSiteLink.For(projection);
        _catalogueResolved = new CataloguePlayableResolution(
            ContentKind.TvShowEpisode, projection, show.Id, show.Name, show.Name, Removed: false);
        var sut = _mocker.CreateInstance<EpisodePublishService>();

        // Act
        var result = await sut.PublishAsync(
            new EpisodePublishRequestWrapper(null, tvEpisode.Id, new EpisodePublishRequest { Tweet = true }),
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(EpisodePublishStatus.Ok);
        result.Outcome!.Tweeted.Should().BeTrue();
        result.Outcome.PodcastId.Should().Be(show.Id);
        _episodeSaveCalled.Should().BeFalse();
        _shortnerWriteCalled.Should().BeFalse();
        _tweeted!.ContentKind.Should().Be(nameof(ContentKind.TvShowEpisode));
        _tweetedUrl.Should().Be(expectedUrl);
    }

    [Fact(DisplayName =
        "When a film was ignored and a tweet succeeds, then clear ignored/removed on the catalogue document and still never save via the episode repository, because unblock must hit the film container.")]
    public async Task film_ignored_tweet_clears_catalogue_flags_without_episode_save()
    {
        // Arrange
        var film = CreateFilm();
        film.Ignored = true;
        var projection = CatalogueParentKindMapper.ToPostProjection(film);
        projection.Episode.Ignored.Should().BeTrue();
        _catalogueResolved = new CataloguePlayableResolution(
            ContentKind.Film, projection, null, null, film.Name.Trim(), Removed: false);
        var sut = _mocker.CreateInstance<EpisodePublishService>();

        // Act
        var result = await sut.PublishAsync(
            new EpisodePublishRequestWrapper(null, film.Id, new EpisodePublishRequest { Tweet = true }),
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(EpisodePublishStatus.Ok);
        _episodeSaveCalled.Should().BeFalse();
        _shortnerWriteCalled.Should().BeFalse();
        _clearedCatalogue.Should().NotBeNull();
        _clearedCatalogue!.Episode.Id.Should().Be(film.Id);
        _tweetedUrl.Should().Be(CataloguePlayableSiteLink.For(projection));
    }

    [Fact(DisplayName =
        "When a film is removed and a tweet succeeds, then publish with the catalogue site link and clear ignored/removed, because item-level removed unblock matches podcast curator publish and Film has no parent.")]
    public async Task removed_film_tweet_publishes_and_clears()
    {
        // Arrange
        var film = CreateFilm();
        film.Removed = true;
        var projection = CatalogueParentKindMapper.ToPostProjection(film);
        projection.Episode.IsRemoved().Should().BeTrue();
        var expectedUrl = CataloguePlayableSiteLink.For(projection);
        _catalogueResolved = new CataloguePlayableResolution(
            ContentKind.Film, projection, null, null, film.Name.Trim(),
            Removed: true, ParentRemoved: false);
        var sut = _mocker.CreateInstance<EpisodePublishService>();

        // Act
        var result = await sut.PublishAsync(
            new EpisodePublishRequestWrapper(null, film.Id, new EpisodePublishRequest { Tweet = true }),
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(EpisodePublishStatus.Ok);
        result.Outcome!.Tweeted.Should().BeTrue();
        _episodeSaveCalled.Should().BeFalse();
        _shortnerWriteCalled.Should().BeFalse();
        _tweetedUrl.Should().Be(expectedUrl);
        _clearedCatalogue.Should().NotBeNull();
        _clearedCatalogue!.Episode.Id.Should().Be(film.Id);
    }

    [Fact(DisplayName =
        "When a news report's organisation is removed, then publish returns NotFound without posting, because a removed parent publisher blocks like a removed podcast and is a client error not a server fault.")]
    public async Task parent_removed_news_publish_not_found()
    {
        // Arrange
        var (organisation, report) = CreateNewsReport();
        organisation.Removed = true;
        var projection = CatalogueParentKindMapper.ToPostProjection(report, organisation);
        _catalogueResolved = new CataloguePlayableResolution(
            ContentKind.NewsReport, projection, organisation.Id, organisation.Name, organisation.Name,
            Removed: true, ParentRemoved: true);
        var sut = _mocker.CreateInstance<EpisodePublishService>();

        // Act
        var result = await sut.PublishAsync(
            new EpisodePublishRequestWrapper(null, report.Id, new EpisodePublishRequest { Tweet = true }),
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(EpisodePublishStatus.NotFound);
        _tweeted.Should().BeNull();
        _shortnerWriteCalled.Should().BeFalse();
        _episodeSaveCalled.Should().BeFalse();
        _clearedCatalogue.Should().BeNull();
    }

    [Fact(DisplayName =
        "When a TV episode's show is removed, then publish returns NotFound without posting, because a removed parent publisher blocks like a removed podcast and is a client error not a server fault.")]
    public async Task parent_removed_tv_publish_not_found()
    {
        // Arrange
        var (show, tvEpisode) = CreateTvEpisode();
        show.Removed = true;
        var projection = CatalogueParentKindMapper.ToPostProjection(tvEpisode, show);
        _catalogueResolved = new CataloguePlayableResolution(
            ContentKind.TvShowEpisode, projection, show.Id, show.Name, show.Name,
            Removed: true, ParentRemoved: true);
        var sut = _mocker.CreateInstance<EpisodePublishService>();

        // Act
        var result = await sut.PublishAsync(
            new EpisodePublishRequestWrapper(null, tvEpisode.Id, new EpisodePublishRequest { Tweet = true }),
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(EpisodePublishStatus.NotFound);
        _tweeted.Should().BeNull();
        _shortnerWriteCalled.Should().BeFalse();
        _episodeSaveCalled.Should().BeFalse();
        _clearedCatalogue.Should().BeNull();
    }

    [Fact(DisplayName =
        "When neither a podcast episode nor a catalogue playable exists, then publish returns NotFound, because a missing id is a client error not a server fault.")]
    public async Task missing_playable_not_found()
    {
        // Arrange
        var sut = _mocker.CreateInstance<EpisodePublishService>();

        // Act
        var result = await sut.PublishAsync(
            new EpisodePublishRequestWrapper(null, _fixture.CreateGuid(), new EpisodePublishRequest { Tweet = true }),
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(EpisodePublishStatus.NotFound);
        _episodeSaveCalled.Should().BeFalse();
        _tweeted.Should().BeNull();
    }

    [Theory(DisplayName =
        "When publishing via a kind route, then skip the podcast episode resolver, use the single-container catalogue resolve, and tweet the catalogue site link, because POST /film|newsreport|tvshowepisode/{id}/publish must only hit that kind's container.")]
    [MemberData(nameof(CataloguePublishKinds))]
    public async Task expected_kind_skips_podcast_resolver_and_uses_kind_resolve(ContentKind expectedKind)
    {
        // Arrange
        var (playableId, resolution, expectedUrl) = ArrangeMatchingKind(expectedKind);
        _kindCatalogueResolved = resolution;
        var podcastCalls = 0;
        _mocker.GetMock<IPodcastEpisodeResolver>()
            .Setup(r => r.ResolvePodcast(It.IsAny<PodcastEpisodeResolverRequest>(), It.IsAny<string>()))
            .Callback(() => podcastCalls++)
            .ReturnsAsync(() => _podcastResolved);
        var sut = _mocker.CreateInstance<EpisodePublishService>();

        // Act
        var result = await sut.PublishAsync(
            new EpisodePublishRequestWrapper(
                null, playableId, new EpisodePublishRequest { Tweet = true }, expectedKind),
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(EpisodePublishStatus.Ok);
        result.Outcome!.Tweeted.Should().BeTrue();
        podcastCalls.Should().Be(0);
        _kindCatalogueResolveCalls.Should().Be(1);
        _threeWayCatalogueResolveCalls.Should().Be(0);
        _tweetedUrl.Should().Be(expectedUrl);
        _episodeSaveCalled.Should().BeFalse();
        _shortnerWriteCalled.Should().BeFalse();
    }

    [Theory(DisplayName =
        "When a kind publish resolve returns a different catalogue ContentKind, then return NotFound without posting, because the kind route must not publish a different container (handler maps NotFound to HTTP 404).")]
    [MemberData(nameof(CataloguePublishKinds))]
    public async Task expected_kind_rejects_cross_kind_resolution(ContentKind expectedKind)
    {
        // Arrange — defensive mismatch: kind-scoped resolve wrongly returns another container
        var wrongKind = expectedKind switch
        {
            ContentKind.Film => ContentKind.NewsReport,
            ContentKind.NewsReport => ContentKind.TvShowEpisode,
            _ => ContentKind.Film
        };
        var (_, wrongResolution, _) = ArrangeMatchingKind(wrongKind);
        _kindCatalogueResolved = wrongResolution;
        var sut = _mocker.CreateInstance<EpisodePublishService>();

        // Act
        var result = await sut.PublishAsync(
            new EpisodePublishRequestWrapper(
                null, wrongResolution.Projection.Episode.Id, new EpisodePublishRequest { Tweet = true },
                expectedKind),
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(EpisodePublishStatus.NotFound);
        _tweeted.Should().BeNull();
        _episodeSaveCalled.Should().BeFalse();
        _kindCatalogueResolveCalls.Should().Be(1);
        _threeWayCatalogueResolveCalls.Should().Be(0);
    }

    [Fact(DisplayName =
        "When a film kind publish does not find the id in the film container, then return NotFound without posting, because a wrong-container or missing id on a kind route is a client 404.")]
    public async Task film_expected_kind_missing_in_container_not_found()
    {
        // Arrange
        _kindCatalogueResolved = null;
        _catalogueResolved = null;
        var sut = _mocker.CreateInstance<EpisodePublishService>();

        // Act
        var result = await sut.PublishAsync(
            new EpisodePublishRequestWrapper(
                null, _fixture.CreateGuid(), new EpisodePublishRequest { Tweet = true }, ContentKind.Film),
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(EpisodePublishStatus.NotFound);
        _tweeted.Should().BeNull();
        _kindCatalogueResolveCalls.Should().Be(1);
        _threeWayCatalogueResolveCalls.Should().Be(0);
    }

    private (Guid PlayableId, CataloguePlayableResolution Resolution, Uri ExpectedUrl) ArrangeMatchingKind(
        ContentKind kind)
    {
        switch (kind)
        {
            case ContentKind.Film:
            {
                var film = CreateFilm();
                var projection = CatalogueParentKindMapper.ToPostProjection(film);
                var resolution = new CataloguePlayableResolution(
                    ContentKind.Film, projection, null, null, film.Name.Trim(), Removed: false);
                return (film.Id, resolution, CataloguePlayableSiteLink.For(projection));
            }
            case ContentKind.NewsReport:
            {
                var (organisation, report) = CreateNewsReport();
                var projection = CatalogueParentKindMapper.ToPostProjection(report, organisation);
                var resolution = new CataloguePlayableResolution(
                    ContentKind.NewsReport, projection, organisation.Id, organisation.Name,
                    organisation.Name, Removed: false);
                return (report.Id, resolution, CataloguePlayableSiteLink.For(projection));
            }
            case ContentKind.TvShowEpisode:
            {
                var (show, tvEpisode) = CreateTvEpisode();
                var projection = CatalogueParentKindMapper.ToPostProjection(tvEpisode, show);
                var resolution = new CataloguePlayableResolution(
                    ContentKind.TvShowEpisode, projection, show.Id, show.Name, show.Name, Removed: false);
                return (tvEpisode.Id, resolution, CataloguePlayableSiteLink.For(projection));
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
        }
    }

    private Film CreateFilm()
    {
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast,
            release: DomainTestFixture.UtcDaysAgo(1).AddHours(12));
        episode.Subjects = [];
        episode.Guests = null;
        return CatalogueParentKindMapper.ToFilm(podcast, episode);
    }

    private (RedditPodcastPoster.Models.News.NewsOrganisation Organisation,
        RedditPodcastPoster.Models.News.NewsReport Report) CreateNewsReport()
    {
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast,
            release: DomainTestFixture.UtcDaysAgo(1).AddHours(18));
        var organisation = CatalogueParentKindMapper.ToNewsOrganisation(podcast);
        return (organisation, CatalogueParentKindMapper.ToNewsReport(episode, organisation));
    }

    private (RedditPodcastPoster.Models.TvShows.TvShow Show,
        RedditPodcastPoster.Models.TvShows.TvShowEpisode Episode) CreateTvEpisode()
    {
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast,
            release: DomainTestFixture.UtcDaysAgo(1).AddHours(9));
        var show = CatalogueParentKindMapper.ToTvShow(podcast);
        return (show, CatalogueParentKindMapper.ToTvShowEpisode(episode, show));
    }
}
