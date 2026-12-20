using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using RedditPodcastPoster.Configuration.Options;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.SocialPosting.Episodes;

namespace RedditPodcastPoster.PodcastServices.Tests.BusinessRules.Indexing;

/// <summary>
/// #1929 (narrows #1674 / #1809): a catalogue playable is posted on its Apple URL (X and Bluesky) only when it has
/// <c>Created</c>. With a Spotify show on the parent and no Spotify URL on the item it is held 6 hours from Created.
/// An item with no Created (every row that exists before the stamp) is never posted on an Apple URL.
/// </summary>
public class CatalogueAppleUrlCreatedRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);

    private PodcastEpisodeFilter CreateSut() =>
        new(
            Options.Create(new DelayedYouTubePublication { EvaluationThreshold = TimeSpan.FromDays(7) }),
            NullLogger<PodcastEpisodeFilter>.Instance,
            _clock);

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    private Podcast CreateParent(bool withSpotifyShow)
    {
        var parent = _fixture.CreatePodcast();
        parent.SpotifyId = withSpotifyShow ? _fixture.CreateSpotifyId() : string.Empty;
        return parent;
    }

    /// <summary>An item whose only service is Apple, created <paramref name="createdAgo"/> ago (null: no Created).</summary>
    private Episode CreateAppleOnly(TimeSpan? createdAgo) =>
        _fixture.CreateStoredEpisode(_fixture.CreatePodcast(), e =>
        {
            e.ReleaseUtc = Now - TimeSpan.FromHours(1);
            e.Services = null;
            e.Ids = null;
            EpisodeServicePresence.Upsert(e, ServiceKeys.Apple,
                new Uri($"https://podcasts.apple.com/podcast/id{_fixture.CreateAppleId()}"), null);
            e.Created = createdAgo is { } ago ? Now - ago : null;
        });

    private async Task<(int Tweet, int Bluesky)> Ready(Podcast parent, Episode episode)
    {
        var sut = CreateSut();
        var tweet = await sut.GetMostRecentUntweetedCataloguePlayables(parent, [episode], numberOfDays: 7);
        var bluesky = await sut.GetMostRecentBlueskyReadyCataloguePlayables(parent, [episode], numberOfDays: 7);
        return (tweet.Count(), bluesky.Count());
    }

    [Theory(DisplayName =
        "A catalogue playable with only an Apple URL and no Created is never posted to X or Bluesky, whether or not its parent has a Spotify show and however old it is, because only an item with Created may be posted on Apple (#1929).")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task apple_only_without_created_is_never_postable(bool withSpotifyShow)
    {
        // Arrange
        var parent = CreateParent(withSpotifyShow);
        var episode = CreateAppleOnly(createdAgo: null);

        // Act
        var ready = await Ready(parent, episode);
        _clock.Advance(TimeSpan.FromDays(3));
        var later = await Ready(parent, episode);

        // Assert
        ready.Should().Be((0, 0));
        later.Should().Be((0, 0));
    }

    [Fact(DisplayName =
        "A catalogue playable with only an Apple URL and a Created inside 6 hours, whose parent has a Spotify show, is held from X and Bluesky, so the post waits for a Spotify player (#1929).")]
    public async Task apple_only_with_created_and_spotify_show_is_held_inside_window()
    {
        // Arrange
        var parent = CreateParent(withSpotifyShow: true);
        var episode = CreateAppleOnly(createdAgo: TimeSpan.FromHours(2));

        // Act
        var ready = await Ready(parent, episode);

        // Assert
        ready.Should().Be((0, 0));
    }

    [Fact(DisplayName =
        "A held Apple-only catalogue playable with a Created is posted to X and Bluesky once 6 hours have passed since Created, because a hold is never indefinite (#1929).")]
    public async Task apple_only_with_created_is_postable_after_window()
    {
        // Arrange
        var parent = CreateParent(withSpotifyShow: true);
        var episode = CreateAppleOnly(createdAgo: TimeSpan.FromHours(5));

        // Act
        var before = await Ready(parent, episode);
        _clock.Advance(TimeSpan.FromHours(1));
        var after = await Ready(parent, episode);

        // Assert
        before.Should().Be((0, 0));
        after.Should().Be((1, 1));
    }

    [Fact(DisplayName =
        "A catalogue playable with only an Apple URL and a Created, whose parent has no Spotify show, is posted at once with Apple, because Spotify can never arrive (#1929).")]
    public async Task apple_only_with_created_and_no_spotify_show_is_postable_at_once()
    {
        // Arrange
        var parent = CreateParent(withSpotifyShow: false);
        var episode = CreateAppleOnly(createdAgo: TimeSpan.FromMinutes(1));

        // Act
        var ready = await Ready(parent, episode);

        // Assert
        ready.Should().Be((1, 1));
    }

    [Fact(DisplayName =
        "An Apple-only catalogue playable with a Created already posted to X is not held from Bluesky, because a post on either platform ends the hold (#1929).")]
    public async Task tweeted_item_is_not_held_from_bluesky()
    {
        // Arrange
        var parent = CreateParent(withSpotifyShow: true);
        var episode = CreateAppleOnly(createdAgo: TimeSpan.FromMinutes(1));
        episode.TweetPost = "tweet-1";

        // Act
        var bluesky = await CreateSut().GetMostRecentBlueskyReadyCataloguePlayables(parent, [episode], numberOfDays: 7);

        // Assert
        bluesky.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "An Apple-only catalogue playable with a Created already posted to Bluesky is not held from X, because a post on either platform ends the hold (#1929).")]
    public async Task bluesky_posted_item_is_not_held_from_x()
    {
        // Arrange
        var parent = CreateParent(withSpotifyShow: true);
        var episode = CreateAppleOnly(createdAgo: TimeSpan.FromMinutes(1));
        episode.BlueskyPost = "at://did:plc:x/app.bsky.feed.post/1";

        // Act
        var tweet = await CreateSut().GetMostRecentUntweetedCataloguePlayables(parent, [episode], numberOfDays: 7);

        // Assert
        tweet.Should().ContainSingle();
    }

    [Theory(DisplayName =
        "A catalogue playable that has a Spotify or a YouTube URL is posted at once whether or not it has a Created, because only a post that would use an Apple URL is gated (#1929).")]
    [InlineData(ServiceKeys.Spotify, true)]
    [InlineData(ServiceKeys.Spotify, false)]
    [InlineData(ServiceKeys.YouTube, true)]
    [InlineData(ServiceKeys.YouTube, false)]
    public async Task spotify_or_youtube_url_is_unaffected_by_created(string serviceKey, bool hasCreated)
    {
        // Arrange
        var parent = CreateParent(withSpotifyShow: true);
        var episode = CreateAppleOnly(createdAgo: hasCreated ? TimeSpan.FromMinutes(1) : null);
        var url = serviceKey == ServiceKeys.Spotify
            ? new Uri($"https://open.spotify.com/episode/{_fixture.CreateSpotifyId()}")
            : new Uri($"https://www.youtube.com/watch?v={_fixture.CreateYouTubeId()}");
        EpisodeServicePresence.Upsert(episode, serviceKey, url, null);

        // Act
        var ready = await Ready(parent, episode);

        // Assert
        ready.Should().Be((1, 1));
    }

    [Theory(DisplayName =
        "A catalogue playable with a streaming URL other than Apple (HBO Max) and no Spotify URL is posted at once whether or not it has a Created, because only an Apple-URL post is gated (#1929).")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task non_apple_streaming_url_is_unaffected_by_created(bool hasCreated)
    {
        // Arrange
        var parent = CreateParent(withSpotifyShow: true);
        var episode = CreateAppleOnly(createdAgo: hasCreated ? TimeSpan.FromMinutes(1) : null);
        episode.Services = null;
        EpisodeServicePresence.Upsert(episode, "hboMax", new Uri($"https://play.max.com/show/{_fixture.CreateGuid():N}"), null);

        // Act
        var ready = await Ready(parent, episode);

        // Assert
        ready.Should().Be((1, 1));
    }

    [Fact(DisplayName =
        "A podcast episode is unaffected: one with a Spotify URL posts at once, and an Apple-only podcast episode with a Created is still not postable (#1929).")]
    public async Task podcast_episode_is_unchanged()
    {
        // Arrange
        var sut = CreateSut();
        var podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        var withSpotify = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast, release: Now - TimeSpan.FromHours(1));
        var appleOnly = CreateAppleOnly(createdAgo: TimeSpan.FromHours(10));

        // Act
        var posted = await sut.GetMostRecentUntweetedEpisodes(podcast, [withSpotify, appleOnly], numberOfDays: 7);

        // Assert
        posted.Should().ContainSingle().Which.Episode.Id.Should().Be(withSpotify.Id);
    }

    [Fact(DisplayName =
        "The social-post projection of a TV episode, a news report and a film carries the stored Created, because the Apple-URL rule reads it from the projection (#1929).")]
    public void projection_carries_created()
    {
        // Arrange
        var stamp = Now.AddHours(-3);
        var show = new TvShow("Synthetic show") { Id = Guid.NewGuid() };
        var organisation = new NewsOrganisation { Id = Guid.NewGuid(), Name = "Synthetic outlet" };
        var tvEpisode = new TvShowEpisode { Id = Guid.NewGuid(), Created = stamp };
        var report = new NewsReport { Id = Guid.NewGuid(), Created = stamp };
        var film = new Film { Id = Guid.NewGuid(), Name = "Synthetic film", Created = stamp };

        // Act
        var tv = CatalogueParentKindMapper.ToPostProjection(tvEpisode, show);
        var news = CatalogueParentKindMapper.ToPostProjection(report, organisation);
        var projectedFilm = CatalogueParentKindMapper.ToPostProjection(film);

        // Assert
        tv.Episode.Created.Should().Be(stamp);
        news.Episode.Created.Should().Be(stamp);
        projectedFilm.Episode.Created.Should().Be(stamp);
    }

    [Fact(DisplayName =
        "Moving an episode to a TV show, news organisation or film keeps its Created, because a move is not a creation and the moved item keeps its original stamp (#1929).")]
    public void a_move_keeps_created()
    {
        // Arrange
        var stamp = Now.AddDays(-9);
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisode(podcast, e => e.Created = stamp);
        var show = new TvShow("Synthetic show") { Id = Guid.NewGuid() };
        var organisation = new NewsOrganisation { Id = Guid.NewGuid(), Name = "Synthetic outlet" };

        // Act
        var tv = CatalogueParentKindMapper.ToTvShowEpisode(episode, show);
        var news = CatalogueParentKindMapper.ToNewsReport(episode, organisation);
        var film = CatalogueParentKindMapper.ToFilm(podcast, episode);
        var filmFromNews = CatalogueParentKindMapper.ToFilm(organisation, news);
        var tvFromNews = CatalogueParentKindMapper.ToTvShowEpisode(news, show);

        // Assert
        tv.Created.Should().Be(stamp);
        news.Created.Should().Be(stamp);
        film.Created.Should().Be(stamp);
        filmFromNews.Created.Should().Be(stamp);
        tvFromNews.Created.Should().Be(stamp);
    }

    [Fact(DisplayName =
        "A moved item with no Created stays without one, because a move never invents a creation stamp (#1929).")]
    public void a_move_never_invents_created()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisode(podcast, e => e.Created = null);
        var show = new TvShow("Synthetic show") { Id = Guid.NewGuid() };

        // Act
        var tv = CatalogueParentKindMapper.ToTvShowEpisode(episode, show);
        var film = CatalogueParentKindMapper.ToFilm(podcast, episode);

        // Assert
        tv.Created.Should().BeNull();
        film.Created.Should().BeNull();
    }
}
