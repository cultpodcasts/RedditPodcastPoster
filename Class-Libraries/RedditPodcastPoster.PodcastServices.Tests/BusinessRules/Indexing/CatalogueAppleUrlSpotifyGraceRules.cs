using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using RedditPodcastPoster.Configuration.Options;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Serialization;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.SocialPosting.Episodes;

namespace RedditPodcastPoster.PodcastServices.Tests.BusinessRules.Indexing;

/// <summary>
/// #1929: a catalogue playable whose post would carry an Apple URL waits up to 6 hours after it was first indexed for
/// a Spotify URL when its parent has a Spotify show (Spotify renders a player in the post; Apple does not).
/// "First indexed" is the stored document's Cosmos <c>_ts</c> (<see cref="Episode.Timestamp"/>).
/// </summary>
public class CatalogueAppleUrlSpotifyGraceRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);

    private PodcastEpisodeFilter CreateSut() =>
        new(
            Options.Create(new DelayedYouTubePublication { EvaluationThreshold = TimeSpan.FromDays(7) }),
            NullLogger<PodcastEpisodeFilter>.Instance,
            _clock);

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    private static long UnixSeconds(DateTime utc) => UtcDateTimes.ToUtcOffset(utc).ToUnixTimeSeconds();

    private Podcast CreateParent(bool withSpotifyShow)
    {
        var parent = _fixture.CreatePodcast();
        parent.SpotifyId = withSpotifyShow ? _fixture.CreateSpotifyId() : string.Empty;
        return parent;
    }

    /// <summary>An item whose only service is Apple, first indexed <paramref name="indexedAgo"/> ago (null: no stamp).</summary>
    private Episode CreateAppleOnly(TimeSpan? indexedAgo, TimeSpan? releasedAgo = null) =>
        _fixture.CreateStoredEpisode(_fixture.CreatePodcast(), e =>
        {
            e.ReleaseUtc = Now - (releasedAgo ?? TimeSpan.FromHours(1));
            e.Services = null;
            e.Ids = null;
            EpisodeServicePresence.Upsert(e, ServiceKeys.Apple,
                new Uri($"https://podcasts.apple.com/podcast/id{_fixture.CreateAppleId()}"), null);
            e.Timestamp = indexedAgo is { } ago ? UnixSeconds(Now - ago) : 0;
        });

    private async Task<(int Tweet, int Bluesky)> Ready(Podcast parent, Episode episode)
    {
        var sut = CreateSut();
        var tweet = await sut.GetMostRecentUntweetedCataloguePlayables(parent, [episode], numberOfDays: 7);
        var bluesky = await sut.GetMostRecentBlueskyReadyCataloguePlayables(parent, [episode], numberOfDays: 7);
        return (tweet.Count(), bluesky.Count());
    }

    [Fact(DisplayName =
        "A catalogue playable with only an Apple URL, whose parent has a Spotify show, is held from X and Bluesky within 6 hours of being first indexed, so the post is not made with an Apple URL before Spotify was given time (#1929).")]
    public async Task apple_only_with_spotify_show_is_held_within_window()
    {
        // Arrange
        var parent = CreateParent(withSpotifyShow: true);
        var episode = CreateAppleOnly(indexedAgo: TimeSpan.FromHours(2));

        // Act
        var ready = await Ready(parent, episode);


        // Assert
        ready.Should().Be((0, 0));
    }

    [Fact(DisplayName =
        "A catalogue playable with only an Apple URL, whose parent has a Spotify show, is posted to X and Bluesky with the Apple URL once 6 hours have passed since it was first indexed, because a hold is never indefinite (#1929).")]
    public async Task apple_only_with_spotify_show_is_posted_after_window()
    {
        // Arrange
        var parent = CreateParent(withSpotifyShow: true);
        var episode = CreateAppleOnly(indexedAgo: TimeSpan.FromHours(6));

        // Act
        var ready = await Ready(parent, episode);


        // Assert
        ready.Should().Be((1, 1));
    }

    [Fact(DisplayName =
        "A hold on an Apple-only catalogue playable ends when time passes with no Spotify URL found (an errored or skipped Spotify lookup changes nothing but the item's URLs), so the same item is held at 5 hours and posted at 7 hours (#1929).")]
    public async Task hold_ends_as_the_clock_passes_with_spotify_still_missing()
    {
        // Arrange
        var parent = CreateParent(withSpotifyShow: true);
        var episode = CreateAppleOnly(indexedAgo: TimeSpan.FromHours(5));

        // Act
        var before = await Ready(parent, episode);
        _clock.Advance(TimeSpan.FromHours(2));
        var after = await Ready(parent, episode);


        // Assert
        before.Should().Be((0, 0));
        after.Should().Be((1, 1));
    }

    [Fact(DisplayName =
        "A catalogue playable with only an Apple URL whose parent has no Spotify show is posted at once with the Apple URL, because Spotify can never arrive (#1929).")]
    public async Task apple_only_without_spotify_show_is_posted_immediately()
    {
        // Arrange
        var parent = CreateParent(withSpotifyShow: false);
        var episode = CreateAppleOnly(indexedAgo: TimeSpan.FromMinutes(5));

        // Act
        var ready = await Ready(parent, episode);


        // Assert
        ready.Should().Be((1, 1));
    }

    [Fact(DisplayName =
        "A catalogue playable with an Apple URL and a Spotify URL is posted at once (with the Spotify URL), because Spotify beats Apple and nothing is waited for (#1929).")]
    public async Task spotify_url_present_is_posted_immediately()
    {
        // Arrange
        var parent = CreateParent(withSpotifyShow: true);
        var episode = CreateAppleOnly(indexedAgo: TimeSpan.FromMinutes(5));
        EpisodeServicePresence.Upsert(episode, ServiceKeys.Spotify,
            new Uri($"https://open.spotify.com/episode/{_fixture.CreateSpotifyId()}"), null);

        // Act
        var ready = await Ready(parent, episode);


        // Assert
        ready.Should().Be((1, 1));
    }

    [Fact(DisplayName =
        "A catalogue playable with an Apple URL and a YouTube URL is posted at once (with the YouTube URL), because the YouTube-first preference is unchanged (#1929).")]
    public async Task youtube_url_present_is_posted_immediately()
    {
        // Arrange
        var parent = CreateParent(withSpotifyShow: true);
        var episode = CreateAppleOnly(indexedAgo: TimeSpan.FromMinutes(5));
        EpisodeServicePresence.Upsert(episode, ServiceKeys.YouTube,
            new Uri($"https://www.youtube.com/watch?v={_fixture.CreateYouTubeId()}"), null);

        // Act
        var ready = await Ready(parent, episode);


        // Assert
        ready.Should().Be((1, 1));
    }

    [Fact(DisplayName =
        "A catalogue playable with a streaming URL other than Apple (HBO Max) and no Spotify URL is posted at once even when its parent has a Spotify show, because only a post that would use an Apple URL is held (#1929).")]
    public async Task non_apple_streaming_url_is_posted_immediately()
    {
        // Arrange
        var parent = CreateParent(withSpotifyShow: true);
        var episode = CreateAppleOnly(indexedAgo: TimeSpan.FromMinutes(5));
        episode.Services = null;
        EpisodeServicePresence.Upsert(episode, "hboMax", new Uri($"https://play.max.com/show/{_fixture.CreateGuid():N}"), null);

        // Act
        var ready = await Ready(parent, episode);


        // Assert
        ready.Should().Be((1, 1));
    }

    [Fact(DisplayName =
        "A catalogue playable with no first-indexed stamp (Cosmos _ts absent or zero) is never held, because an old or unstamped item must not wait for Spotify (#1929).")]
    public async Task missing_indexed_stamp_is_never_held()
    {
        // Arrange
        var parent = CreateParent(withSpotifyShow: true);
        var episode = CreateAppleOnly(indexedAgo: null);

        // Act
        var ready = await Ready(parent, episode);


        // Assert
        ready.Should().Be((1, 1));
    }

    [Fact(DisplayName =
        "A catalogue playable released more than 24 hours ago is never held, even if its document was rewritten minutes ago (which moves Cosmos _ts), because a hold has a hard bound from the release (#1929).")]
    public async Task old_release_is_never_held_even_when_rewritten_recently()
    {
        // Arrange
        var parent = CreateParent(withSpotifyShow: true);
        var episode = CreateAppleOnly(indexedAgo: TimeSpan.FromMinutes(10), releasedAgo: TimeSpan.FromHours(30));

        // Act
        var ready = await Ready(parent, episode);


        // Assert
        ready.Should().Be((1, 1));
    }

    [Fact(DisplayName =
        "An Apple-only catalogue playable already posted to X is not held from Bluesky even when marking it tweeted moved Cosmos _ts to now, because the post itself must not restart the 6-hour window (#1929).")]
    public async Task tweeted_item_is_not_held_from_bluesky()
    {
        // Arrange
        var parent = CreateParent(withSpotifyShow: true);
        var episode = CreateAppleOnly(indexedAgo: TimeSpan.FromSeconds(5));
        episode.TweetPost = "tweet-1";
        var sut = CreateSut();

        // Act
        var bluesky = await sut.GetMostRecentBlueskyReadyCataloguePlayables(parent, [episode], numberOfDays: 7);

        // Assert
        bluesky.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "An Apple-only catalogue playable already posted to Bluesky is not held from X even when marking it posted moved Cosmos _ts to now, because the post itself must not restart the 6-hour window (#1929).")]
    public async Task bluesky_posted_item_is_not_held_from_x()
    {
        // Arrange
        var parent = CreateParent(withSpotifyShow: true);
        var episode = CreateAppleOnly(indexedAgo: TimeSpan.FromSeconds(5));
        episode.BlueskyPost = "at://did:plc:x/app.bsky.feed.post/1";
        var sut = CreateSut();

        // Act
        var tweet = await sut.GetMostRecentUntweetedCataloguePlayables(parent, [episode], numberOfDays: 7);

        // Assert
        tweet.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "An unposted Apple-only catalogue playable with a fresh Cosmos _ts is still held, so the already-posted exemption applies only to items posted on another platform (#1929).")]
    public async Task unposted_item_with_fresh_stamp_is_still_held()
    {
        // Arrange
        var parent = CreateParent(withSpotifyShow: true);
        var episode = CreateAppleOnly(indexedAgo: TimeSpan.FromSeconds(5));

        // Act
        var ready = await Ready(parent, episode);

        // Assert
        ready.Should().Be((0, 0));
    }

    [Fact(DisplayName =
        "A catalogue playable whose Cosmos _ts is out of range is never held and does not throw, because a corrupt stamp must not fail the whole posting activity (#1929).")]
    public async Task out_of_range_stamp_is_never_held()
    {
        // Arrange
        var parent = CreateParent(withSpotifyShow: true);
        var episode = CreateAppleOnly(indexedAgo: TimeSpan.FromHours(1));
        episode.Timestamp = long.MaxValue;

        // Act
        var ready = await Ready(parent, episode);

        // Assert
        ready.Should().Be((1, 1));
    }
    [Fact(DisplayName =
        "A podcast episode is unaffected by the Apple hold: one with a Spotify URL first indexed minutes ago is posted at once, and an Apple-only podcast episode is still not postable (#1929).")]
    public async Task podcast_episode_is_unchanged()
    {
        // Arrange
        var sut = CreateSut();
        var podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        var withSpotify = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast, release: Now - TimeSpan.FromHours(1));
        withSpotify.Timestamp = UnixSeconds(Now - TimeSpan.FromMinutes(5));
        var appleOnly = CreateAppleOnly(indexedAgo: TimeSpan.FromMinutes(5));

        // Act
        var posted = await sut.GetMostRecentUntweetedEpisodes(podcast, [withSpotify, appleOnly], numberOfDays: 7);


        // Assert
        posted.Should().ContainSingle().Which.Episode.Id.Should().Be(withSpotify.Id);
    }

    [Fact(DisplayName =
        "The social-post projection of a TV episode and of a film carries the stored document's Cosmos _ts, because the grace window is measured from it (#1929).")]
    public void projection_carries_the_stored_timestamp()
    {
        // Arrange
        var show = new TvShow("Synthetic show") { Id = Guid.NewGuid() };
        var tvEpisode = new TvShowEpisode { Id = Guid.NewGuid(), Timestamp = 1_700_000_123 };
        var film = new Film { Id = Guid.NewGuid(), Name = "Synthetic film", Timestamp = 1_700_000_456 };

        // Act
        var tv = CatalogueParentKindMapper.ToPostProjection(tvEpisode, show);
        var projectedFilm = CatalogueParentKindMapper.ToPostProjection(film);


        // Assert
        tv.Episode.Timestamp.Should().Be(1_700_000_123);
        projectedFilm.Episode.Timestamp.Should().Be(1_700_000_456);
    }
}
