using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Configuration.Options;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.SocialPosting.Episodes;

namespace RedditPodcastPoster.PodcastServices.Tests.BusinessRules.Indexing;

public class PodcastEpisodeFilterRules
{
    private readonly DomainTestFixture _fixture = new();

    private PodcastEpisodeFilter CreateSut() =>
        new(
            Options.Create(new DelayedYouTubePublication { EvaluationThreshold = TimeSpan.FromDays(7) }),
            NullLogger<PodcastEpisodeFilter>.Instance);

    [Fact(DisplayName =
        "YouTube release-authority episodes with Spotify but no YouTube URL are not Bluesky-ready.")]
    public async Task youtube_ra_spotify_only_not_bluesky_ready()
    {
        // Arrange
        var sut = CreateSut();
        var podcast = CreateYouTubeAuthorityPodcast();
        var episode = _fixture.CreateStoredEpisodeWithSpotifyOnly(
            podcast,
            release: DomainTestFixture.UtcAtTime(-2, _fixture.CreateNonMidnightTimeOfDay()));

        // Act
        var ready = await sut.GetMostRecentBlueskyReadyEpisodes(podcast, [episode], numberOfDays: 7);

        // Assert
        ready.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "YouTube release-authority episodes with a YouTube URL are Bluesky-ready.")]
    public async Task youtube_ra_with_youtube_url_is_bluesky_ready()
    {
        // Arrange
        var sut = CreateSut();
        var podcast = CreateYouTubeAuthorityPodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(
            podcast,
            release: DomainTestFixture.UtcAtTime(-2, _fixture.CreateNonMidnightTimeOfDay()));

        // Act
        var ready = await sut.GetMostRecentBlueskyReadyEpisodes(podcast, [episode], numberOfDays: 7);

        // Assert
        ready.Should().ContainSingle().Which.Episode.Id.Should().Be(episode.Id);
    }

    [Fact(DisplayName =
        "Non-YouTube release-authority episodes remain Bluesky-ready with Spotify-only URLs.")]
    public async Task spotify_ra_spotify_only_is_bluesky_ready()
    {
        // Arrange
        var sut = CreateSut();
        var podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        var episode = _fixture.CreateStoredEpisodeWithSpotifyOnly(
            podcast,
            release: DomainTestFixture.UtcAtTime(-2, _fixture.CreateNonMidnightTimeOfDay()));

        // Act
        var ready = await sut.GetMostRecentBlueskyReadyEpisodes(podcast, [episode], numberOfDays: 7);

        // Assert
        ready.Should().ContainSingle().Which.Episode.Id.Should().Be(episode.Id);
    }

    [Fact(DisplayName =
        "Episodes with a stored BlueskyPost AT URI are not Bluesky-ready.")]
    public async Task bluesky_post_uri_excludes_from_bluesky_ready()
    {
        // Arrange
        var sut = CreateSut();
        var podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        var episode = _fixture.CreateStoredEpisodeWithSpotifyOnly(
            podcast,
            release: DomainTestFixture.UtcAtTime(-2, _fixture.CreateNonMidnightTimeOfDay()));
        episode.BlueskyPost = "at://did:plc:example/app.bsky.feed.post/3k2yuhir2j2";

        // Act
        var ready = await sut.GetMostRecentBlueskyReadyEpisodes(podcast, [episode], numberOfDays: 7);

        // Assert
        ready.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Episodes with legacy OldBlueskyPosted true are not Bluesky-ready.")]
    public async Task legacy_old_bluesky_posted_excludes_from_bluesky_ready()
    {
        // Arrange
        var sut = CreateSut();
        var podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        var episode = _fixture.CreateStoredEpisodeWithSpotifyOnly(
            podcast,
            release: DomainTestFixture.UtcAtTime(-2, _fixture.CreateNonMidnightTimeOfDay()));
        episode.OldBlueskyPosted = true;

        // Act
        var ready = await sut.GetMostRecentBlueskyReadyEpisodes(podcast, [episode], numberOfDays: 7);

        // Assert
        ready.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "YouTube release-authority episodes with Spotify but no YouTube URL are not tweet-ready.")]
    public async Task youtube_ra_spotify_only_not_tweet_ready()
    {
        // Arrange
        var sut = CreateSut();
        var podcast = CreateYouTubeAuthorityPodcast();
        var episode = _fixture.CreateStoredEpisodeWithSpotifyOnly(
            podcast,
            release: DomainTestFixture.UtcAtTime(-2, _fixture.CreateNonMidnightTimeOfDay()));
        episode.OldTweeted = false;

        // Act
        var ready = await sut.GetMostRecentUntweetedEpisodes(podcast, [episode], numberOfDays: 7);

        // Assert
        ready.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When an episode has only TweetSkipReason set, then it is excluded from untweeted candidates, because a later hourly run must not rewrite the shortener for a permanent form failure.")]
    public async Task tweet_skip_reason_only_excludes_from_untweeted()
    {
        // Arrange
        var sut = CreateSut();
        var podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        var skipReason = _fixture.Create<string>();
        var skipped = _fixture.CreateStoredEpisodeWithSpotifyOnly(
            podcast,
            release: DomainTestFixture.UtcAtTime(-2, _fixture.CreateNonMidnightTimeOfDay()));
        skipped.TweetSkipReason = skipReason;
        skipped.OldTweeted = false;
        skipped.TweetPost = null;
        var eligible = _fixture.CreateStoredEpisodeWithSpotifyOnly(
            podcast,
            release: DomainTestFixture.UtcAtTime(-1, _fixture.CreateNonMidnightTimeOfDay()));
        eligible.OldTweeted = false;
        eligible.TweetPost = null;

        // Act
        var ready = await sut.GetMostRecentUntweetedEpisodes(
            podcast, [skipped, eligible], numberOfDays: 7);

        // Assert
        ready.Should().ContainSingle().Which.Episode.Id.Should().Be(eligible.Id);
        skipped.Tweeted.Should().BeTrue();
        skipped.OldTweeted.Should().BeFalse();
    }

    [Fact(DisplayName =
        "When an audio-first (Spotify-authority) podcast has a positive YouTube publishing delay and its Spotify-only episode " +
        "is still inside release + offset, it is not tweet-ready, because audio-first shows keep waiting for the delayed YouTube upload (#1375).")]
    public async Task audio_first_positive_delay_spotify_only_inside_window_not_tweet_ready()
    {
        // Arrange
        var sut = CreateSut();
        var podcast = CreateAudioFirstPodcastWithPositiveDelay();
        var episode = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast, release: DateTime.UtcNow.AddHours(-1));
        episode.OldTweeted = false;

        // Act
        var ready = await sut.GetMostRecentUntweetedEpisodes(podcast, [episode], numberOfDays: 7);

        // Assert
        ready.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When an audio-first (Spotify-authority) podcast has a positive YouTube publishing delay and its Spotify-only episode " +
        "is still inside release + offset, it is not Bluesky-ready, because audio-first shows keep waiting for the delayed YouTube upload (#1375).")]
    public async Task audio_first_positive_delay_spotify_only_inside_window_not_bluesky_ready()
    {
        // Arrange
        var sut = CreateSut();
        var podcast = CreateAudioFirstPodcastWithPositiveDelay();
        var episode = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast, release: DateTime.UtcNow.AddHours(-1));

        // Act
        var ready = await sut.GetMostRecentBlueskyReadyEpisodes(podcast, [episode], numberOfDays: 7);

        // Assert
        ready.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When an audio-first (Spotify-authority) podcast's positive YouTube publishing delay has passed, its Spotify-only episode " +
        "is tweet-ready, because the hold only lasts until release + offset.")]
    public async Task audio_first_positive_delay_spotify_only_after_window_is_tweet_ready()
    {
        // Arrange
        var sut = CreateSut();
        var podcast = CreateAudioFirstPodcastWithPositiveDelay();
        var episode = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast, release: DateTime.UtcNow.AddDays(-2));
        episode.OldTweeted = false;

        // Act
        var ready = await sut.GetMostRecentUntweetedEpisodes(podcast, [episode], numberOfDays: 7);

        // Assert
        ready.Should().ContainSingle().Which.Episode.Id.Should().Be(episode.Id);
    }

    [Fact(DisplayName =
        "When an audio-first (Spotify-authority) podcast's positive YouTube publishing delay has passed, its Spotify-only episode " +
        "is Bluesky-ready, because the hold only lasts until release + offset.")]
    public async Task audio_first_positive_delay_spotify_only_after_window_is_bluesky_ready()
    {
        // Arrange
        var sut = CreateSut();
        var podcast = CreateAudioFirstPodcastWithPositiveDelay();
        var episode = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast, release: DateTime.UtcNow.AddDays(-2));

        // Act
        var ready = await sut.GetMostRecentBlueskyReadyEpisodes(podcast, [episode], numberOfDays: 7);

        // Assert
        ready.Should().ContainSingle().Which.Episode.Id.Should().Be(episode.Id);
    }

    private Podcast CreateAudioFirstPodcastWithPositiveDelay()
    {
        var podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        podcast.YouTubeChannelId = _fixture.CreateYouTubeChannelId();
        podcast.YouTubePublicationOffset = TimeSpan.FromHours(6).Ticks;
        return podcast;
    }

    // ---- #1674: streaming-only catalogue playables -------------------------------------------

    /// <summary>A stored episode whose only services are HBO Max and Discovery+ (no YouTube, Spotify or Apple).</summary>
    private Episode CreateStreamingOnlyEpisode(Podcast podcast, Action<Episode>? customise = null, int releasedDaysAgo = 2) =>
        _fixture.CreateStoredEpisode(podcast, e =>
        {
            e.ReleaseUtc = DomainTestFixture.UtcAtTime(-releasedDaysAgo, _fixture.CreateNonMidnightTimeOfDay());
            e.Services = null;
            e.Ids = null;
            EpisodeServicePresence.Upsert(e, "hboMax", new Uri($"https://play.max.com/show/{_fixture.CreateGuid():N}"), null);
            EpisodeServicePresence.Upsert(e, "discoveryPlus",
                new Uri($"https://www.discoveryplus.com/show/{_fixture.CreateGuid():N}"), null);
            customise?.Invoke(e);
        });

    [Fact(DisplayName =
        "A streaming-only catalogue playable (HBO Max and Discovery+ URLs, no YouTube or Spotify) is tweet-ready, because a TV episode, news report or film is posted with any watch/listen URL (#1674).")]
    public async Task streaming_only_catalogue_playable_is_tweet_ready()
    {
        // Arrange
        var sut = CreateSut();
        var parent = _fixture.CreatePodcast();
        var episode = CreateStreamingOnlyEpisode(parent);

        // Act
        var ready = await sut.GetMostRecentUntweetedCataloguePlayables(parent, [episode], numberOfDays: 7);

        // Assert
        ready.Should().ContainSingle().Which.Episode.Id.Should().Be(episode.Id);
    }

    [Fact(DisplayName =
        "A streaming-only catalogue playable (HBO Max and Discovery+ URLs, no YouTube or Spotify) is Bluesky-ready, because a TV episode, news report or film is posted with any watch/listen URL (#1674).")]
    public async Task streaming_only_catalogue_playable_is_bluesky_ready()
    {
        // Arrange
        var sut = CreateSut();
        var parent = _fixture.CreatePodcast();
        var episode = CreateStreamingOnlyEpisode(parent);

        // Act
        var ready = await sut.GetMostRecentBlueskyReadyCataloguePlayables(parent, [episode], numberOfDays: 7);

        // Assert
        ready.Should().ContainSingle().Which.Episode.Id.Should().Be(episode.Id);
    }

    [Fact(DisplayName =
        "A catalogue playable with no watch/listen URL at all is neither tweet-ready nor Bluesky-ready, because the CultPodcasts page link alone is not something to watch or listen to.")]
    public async Task catalogue_playable_with_no_url_is_not_postable()
    {
        // Arrange
        var sut = CreateSut();
        var parent = _fixture.CreatePodcast();
        var episode = CreateStreamingOnlyEpisode(parent, e => e.Services = null);

        // Act
        var tweet = await sut.GetMostRecentUntweetedCataloguePlayables(parent, [episode], numberOfDays: 7);
        var bluesky = await sut.GetMostRecentBlueskyReadyCataloguePlayables(parent, [episode], numberOfDays: 7);

        // Assert
        tweet.Should().BeEmpty();
        bluesky.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A podcast episode with only streaming-service URLs is not tweet-ready or Bluesky-ready, because the widened rule is for catalogue playables only (#1674).")]
    public async Task streaming_only_podcast_episode_is_not_postable()
    {
        // Arrange
        var sut = CreateSut();
        var podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        var episode = CreateStreamingOnlyEpisode(podcast);

        // Act
        var tweet = await sut.GetMostRecentUntweetedEpisodes(podcast, [episode], numberOfDays: 7);
        var bluesky = await sut.GetMostRecentBlueskyReadyEpisodes(podcast, [episode], numberOfDays: 7);

        // Assert
        tweet.Should().BeEmpty();
        bluesky.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A podcast episode with only an Apple URL is not tweet-ready or Bluesky-ready, because podcast posts still need a YouTube or Spotify URL (#1674 leaves podcasts unchanged).")]
    public async Task apple_only_podcast_episode_is_not_postable()
    {
        // Arrange
        var sut = CreateSut();
        var podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        var episode = CreateStreamingOnlyEpisode(podcast, e =>
        {
            e.Services = null;
            EpisodeServicePresence.Upsert(e, ServiceKeys.Apple,
                new Uri($"https://podcasts.apple.com/podcast/id{_fixture.CreateAppleId()}"), null);
        });

        // Act
        var tweet = await sut.GetMostRecentUntweetedEpisodes(podcast, [episode], numberOfDays: 7);
        var bluesky = await sut.GetMostRecentBlueskyReadyEpisodes(podcast, [episode], numberOfDays: 7);

        // Assert
        tweet.Should().BeEmpty();
        bluesky.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A catalogue playable of a YouTube-authority parent with no YouTube URL is neither tweet-ready nor Bluesky-ready, because the YouTube-authority rule still holds for catalogue items (#1674).")]
    public async Task youtube_authority_catalogue_playable_without_youtube_url_is_not_postable()
    {
        // Arrange
        var sut = CreateSut();
        var parent = CreateYouTubeAuthorityPodcast();
        var spotifyOnly = _fixture.CreateStoredEpisodeWithSpotifyOnly(
            parent,
            release: DomainTestFixture.UtcAtTime(-2, _fixture.CreateNonMidnightTimeOfDay()));
        var streamingOnly = CreateStreamingOnlyEpisode(parent);

        // Act
        var tweet = await sut.GetMostRecentUntweetedCataloguePlayables(parent, [spotifyOnly, streamingOnly], numberOfDays: 7);
        var bluesky = await sut.GetMostRecentBlueskyReadyCataloguePlayables(parent, [spotifyOnly, streamingOnly], numberOfDays: 7);

        // Assert
        tweet.Should().BeEmpty();
        bluesky.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A catalogue playable of a YouTube-authority parent with a YouTube URL is tweet-ready and Bluesky-ready, because the YouTube-authority rule is met (#1674).")]
    public async Task youtube_authority_catalogue_playable_with_youtube_url_is_postable()
    {
        // Arrange
        var sut = CreateSut();
        var parent = CreateYouTubeAuthorityPodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(
            parent,
            release: DomainTestFixture.UtcAtTime(-2, _fixture.CreateNonMidnightTimeOfDay()));

        // Act
        var tweet = await sut.GetMostRecentUntweetedCataloguePlayables(parent, [episode], numberOfDays: 7);
        var bluesky = await sut.GetMostRecentBlueskyReadyCataloguePlayables(parent, [episode], numberOfDays: 7);

        // Assert
        tweet.Should().ContainSingle().Which.Episode.Id.Should().Be(episode.Id);
        bluesky.Should().ContainSingle().Which.Episode.Id.Should().Be(episode.Id);
    }

    [Fact(DisplayName =
        "A catalogue playable of an audio-first parent with a positive YouTube delay is held inside the delay and selected once it has passed, because the publishing delay still applies to catalogue items (#1674).")]
    public async Task catalogue_playable_respects_the_youtube_publishing_delay()
    {
        // Arrange
        var sut = CreateSut();
        var parent = CreateAudioFirstPodcastWithPositiveDelay();
        var insideDelay = _fixture.CreateStoredEpisodeWithSpotifyOnly(parent, release: DateTime.UtcNow.AddHours(-1));
        var afterDelay = _fixture.CreateStoredEpisodeWithSpotifyOnly(parent, release: DateTime.UtcNow.AddDays(-2));

        // Act
        var tweetInside = await sut.GetMostRecentUntweetedCataloguePlayables(parent, [insideDelay], numberOfDays: 7);
        var blueskyInside = await sut.GetMostRecentBlueskyReadyCataloguePlayables(parent, [insideDelay], numberOfDays: 7);
        var tweetAfter = await sut.GetMostRecentUntweetedCataloguePlayables(parent, [afterDelay], numberOfDays: 7);
        var blueskyAfter = await sut.GetMostRecentBlueskyReadyCataloguePlayables(parent, [afterDelay], numberOfDays: 7);

        // Assert
        tweetInside.Should().BeEmpty();
        blueskyInside.Should().BeEmpty();
        tweetAfter.Should().ContainSingle().Which.Episode.Id.Should().Be(afterDelay.Id);
        blueskyAfter.Should().ContainSingle().Which.Episode.Id.Should().Be(afterDelay.Id);
    }
    [Theory(DisplayName =
        "A streaming-only catalogue playable that is removed, ignored, held for approval, rejected, already tweeted, already posted to Bluesky or outside the days window is not selected, because the existing holds still apply (#1674).")]
    [InlineData("removed")]
    [InlineData("ignored")]
    [InlineData("awaiting-approval")]
    [InlineData("rejected")]
    [InlineData("tweeted")]
    [InlineData("bluesky-posted")]
    [InlineData("outside-window")]
    public async Task streaming_only_catalogue_playable_keeps_every_hold(string hold)
    {
        // Arrange
        var sut = CreateSut();
        var parent = _fixture.CreatePodcast();
        var episode = CreateStreamingOnlyEpisode(parent, e =>
        {
            switch (hold)
            {
                case "removed": e.Removed = true; break;
                case "ignored": e.Ignored = true; break;
                case "awaiting-approval": e.ApprovalStatus = ApprovalStatus.AwaitingApproval; break;
                case "rejected": e.ApprovalStatus = ApprovalStatus.Rejected; break;
                case "tweeted": e.TweetPost = _fixture.CreateGuid().ToString("N"); break;
                case "bluesky-posted": e.BlueskyPost = $"at://did:plc:synthetic/app.bsky.feed.post/{_fixture.CreateGuid():N}"; break;
            }
        }, releasedDaysAgo: hold == "outside-window" ? 20 : 2);

        // Act
        var tweet = await sut.GetMostRecentUntweetedCataloguePlayables(parent, [episode], numberOfDays: 7);
        var bluesky = await sut.GetMostRecentBlueskyReadyCataloguePlayables(parent, [episode], numberOfDays: 7);

        // Assert
        if (hold != "bluesky-posted")
        {
            tweet.Should().BeEmpty();
        }
        else
        {
            tweet.Should().ContainSingle("a Bluesky post does not hold the tweet");
        }

        if (hold != "tweeted")
        {
            bluesky.Should().BeEmpty();
        }
        else
        {
            bluesky.Should().ContainSingle("a tweet does not hold the Bluesky post");
        }
    }

    private Podcast CreateYouTubeAuthorityPodcast() =>        _fixture.CreateYouTubeReleaseAuthorityPodcastWithNegativeDelay();

    [Fact(DisplayName =
        "A podcast episode that took the state of an already tweeted and Bluesky-posted episode (#1898) is neither tweet-ready nor Bluesky-ready, because the carried state stops the hourly jobs posting the same video again.")]
    public async Task podcast_episode_with_carried_state_is_not_tweet_or_bluesky_ready()
    {
        // Arrange
        var sut = CreateSut();
        var podcast = CreateYouTubeAuthorityPodcast();
        var release = DomainTestFixture.UtcAtTime(-1, _fixture.CreateNonMidnightTimeOfDay());
        var target = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast, release: release);
        var source = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast, release: release);
        source.TweetPost = _fixture.CreateTitle();
        source.BlueskyPost = _fixture.CreateTitle();
        PostStateCarry.Carry(source, target);

        // Act
        var tweet = await sut.GetMostRecentUntweetedEpisodes(podcast, [target], numberOfDays: 2);
        var bluesky = await sut.GetMostRecentBlueskyReadyEpisodes(podcast, [target], numberOfDays: 2);

        // Assert
        tweet.Should().BeEmpty();
        bluesky.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A podcast episode that took the state of an episode that was never posted (#1898) stays tweet-ready and Bluesky-ready, because nothing is carried when nothing was posted.")]
    public async Task podcast_episode_taking_an_unposted_episode_stays_ready()
    {
        // Arrange
        var sut = CreateSut();
        var podcast = CreateYouTubeAuthorityPodcast();
        var release = DomainTestFixture.UtcAtTime(-1, _fixture.CreateNonMidnightTimeOfDay());
        var target = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast, release: release);
        var source = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast, release: release);
        PostStateCarry.Carry(source, target);

        // Act
        var tweet = await sut.GetMostRecentUntweetedEpisodes(podcast, [target], numberOfDays: 2);
        var bluesky = await sut.GetMostRecentBlueskyReadyEpisodes(podcast, [target], numberOfDays: 2);

        // Assert
        tweet.Should().ContainSingle().Which.Episode.Id.Should().Be(target.Id);
        bluesky.Should().ContainSingle().Which.Episode.Id.Should().Be(target.Id);
    }
}
