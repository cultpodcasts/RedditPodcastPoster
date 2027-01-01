using System.Text.RegularExpressions;
using System.Xml;
using FluentAssertions;
using Google.Apis.YouTube.v3.Data;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.Matching;
using RedditPodcastPoster.Episodes.TestSupport;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.YouTube.Clients;
using RedditPodcastPoster.PodcastServices.YouTube.Extensions;
using RedditPodcastPoster.PodcastServices.YouTube.Services;
using RedditPodcastPoster.PodcastServices.YouTube.Video;
using EpisodeModel = RedditPodcastPoster.Models.Episodes.Episode;

namespace RedditPodcastPoster.PodcastServices.YouTube.Tests.Finders;

/// <summary>
/// #1675: YouTube enrichment honours the podcast's <c>episodeMatchRegex</c>. The shape is the incident's: a podcast
/// that renumbers its YouTube uploads from EP 1 ("EP N - ...") and an audio episode titled "S4 Ep41: EP 41". The
/// "EP N" / "Ep41" prefixes depend on the stored regex so they are literals (unit-tests.mdc: a regex-dependent
/// title may stay literal); every other word is synthetic.
/// </summary>
public class YouTubeFindersEpisodeMatchRegexRules
{
    // The regex stored for the incident's podcast.
    private const string IncidentRegex = @"(?i)\b(?:ep|episode)\s*#?\s*(?'episodematch'\d+)";
    private const string AudioEpisode41Title = "S4 Ep41: EP 41";
    private const string VideoEpisode6Title = "EP 6 - Alpha topic: Beta subtitle by Gamma Host";

    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly Dictionary<string, TimeSpan> _durations = new();

    public YouTubeFindersEpisodeMatchRegexRules()
    {
        var realMatcher = EpisodeDomainTestServices.CreatePlatformMatcher();
        _mocker.GetMock<IEpisodePlatformMatcher>()
            .Setup(x => x.IsCatalogueMatch(
                It.IsAny<EpisodeModel>(),
                It.IsAny<EpisodeModel>(),
                It.IsAny<PodcastBase>(),
                It.IsAny<Regex>()))
            .Returns((EpisodeModel e1, EpisodeModel e2, Podcast p, Regex r) =>
                realMatcher.IsCatalogueMatch(e1, e2, p, r));
        _mocker.GetMock<ITolerantYouTubeVideoService>()
            .Setup(x => x.GetVideoContentDetails(
                It.IsAny<IYouTubeServiceWrapper>(),
                It.IsAny<IEnumerable<string>>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<bool>(),
                It.IsAny<bool>(),
                It.IsAny<bool>()))
            .ReturnsAsync((
                IYouTubeServiceWrapper _,
                IEnumerable<string> videoIds,
                IndexingContext _,
                bool _,
                bool _,
                bool _) =>
                videoIds.Select(id => CreateCompletedVideo(
                    id, _durations.TryGetValue(id, out var duration) ? duration : TimeSpan.FromMinutes(20))).ToList());
    }

    private PlaylistItemFinder PlaylistFinder => _mocker.CreateInstance<PlaylistItemFinder>();
    private YouTubeSearchResultFinder SearchFinder => _mocker.CreateInstance<YouTubeSearchResultFinder>();

    [Fact(DisplayName =
        "When the podcast has an episode-match regex and the only video states a different episode number, " +
        "the playlist finder rejects it even though its duration is identical.")]
    public async Task playlist_finder_rejects_video_with_a_different_regex_episode_number()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p => p.EpisodeMatchRegex = IncidentRegex);
        var episodeLength = _fixture.CreateDuration();
        var videoId = _fixture.CreateYouTubeId();
        var episode = BuildEpisode(AudioEpisode41Title, episodeLength, DomainTestFixture.UtcDaysAgo(1));
        _durations[videoId] = episodeLength;
        var playlistItems = new List<PlaylistItem>
        {
            CreatePlaylistItem(videoId, VideoEpisode6Title, DomainTestFixture.UtcDaysAgo(1))
        };

        // Act
        var result = await PlaylistFinder.FindMatchingYouTubeVideo(
            episode, playlistItems, youTubePublishDelay: null, new IndexingContext(), podcast);

        // Assert
        result.Should().BeNull();
    }

    [Fact(DisplayName =
        "A podcast without an episode-match regex gets no new episode-number veto: a video with a different ep marker " +
        "but the same release day and an identical duration is matched exactly as it was before #1675.")]
    public async Task playlist_finder_keeps_its_existing_behaviour_without_a_regex()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p => p.EpisodeMatchRegex = string.Empty);
        var episodeLength = _fixture.CreateDuration();
        var videoId = _fixture.CreateYouTubeId();
        var episode = BuildEpisode(AudioEpisode41Title, episodeLength, DomainTestFixture.UtcDaysAgo(1));
        _durations[videoId] = episodeLength;
        var playlistItems = new List<PlaylistItem>
        {
            CreatePlaylistItem(videoId, VideoEpisode6Title, DomainTestFixture.UtcDaysAgo(1))
        };

        // Act
        var result = await PlaylistFinder.FindMatchingYouTubeVideo(
            episode, playlistItems, youTubePublishDelay: null, new IndexingContext(), podcast);

        // Assert
        result.Should().NotBeNull();
    }

    [Fact(DisplayName =
        "When the regex gives the audio episode and the video the same episodematch, the playlist finder accepts the " +
        "video although it was uploaded months after the audio, because the duration is acceptable.")]
    public async Task playlist_finder_accepts_the_video_with_the_same_regex_episode_number_months_later()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p => p.EpisodeMatchRegex = IncidentRegex);
        var episodeLength = TimeSpan.FromSeconds(3437);
        var videoId = _fixture.CreateYouTubeId();
        var episode = BuildEpisode($"EP 6 {_fixture.CreateTitle()}", episodeLength, DomainTestFixture.UtcDaysAgo(200));
        _durations[videoId] = TimeSpan.FromSeconds(3409);
        var playlistItems = new List<PlaylistItem>
        {
            CreatePlaylistItem(videoId, VideoEpisode6Title, DomainTestFixture.UtcDaysAgo(1))
        };

        // Act
        var result = await PlaylistFinder.FindMatchingYouTubeVideo(
            episode, playlistItems, youTubePublishDelay: null, new IndexingContext(), podcast);

        // Assert
        result.Should().NotBeNull();
        result!.PlaylistItem!.GetVideoId().Should().Be(videoId);
    }

    [Fact(DisplayName =
        "When several videos are on offer, the playlist finder picks the one whose regex episodematch equals the " +
        "episode's and ignores the video numbered EP 6.")]
    public async Task playlist_finder_picks_the_video_with_the_equal_regex_episode_number()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p => p.EpisodeMatchRegex = IncidentRegex);
        var episodeLength = _fixture.CreateDuration();
        var otherVideoId = _fixture.CreateYouTubeId();
        var matchingVideoId = _fixture.CreateYouTubeId();
        var episode = BuildEpisode(AudioEpisode41Title, episodeLength, DomainTestFixture.UtcDaysAgo(150));
        _durations[otherVideoId] = episodeLength;
        _durations[matchingVideoId] = episodeLength;
        var playlistItems = new List<PlaylistItem>
        {
            CreatePlaylistItem(otherVideoId, VideoEpisode6Title, DomainTestFixture.UtcDaysAgo(2)),
            CreatePlaylistItem(matchingVideoId, $"EP 41 - {_fixture.CreateTitle()}", DomainTestFixture.UtcDaysAgo(1))
        };

        // Act
        var result = await PlaylistFinder.FindMatchingYouTubeVideo(
            episode, playlistItems, youTubePublishDelay: null, new IndexingContext(), podcast);

        // Assert
        result.Should().NotBeNull();
        result!.PlaylistItem!.GetVideoId().Should().Be(matchingVideoId);
    }

    [Fact(DisplayName =
        "When the podcast has no episode-match regex and the video title is the episode title, " +
        "the playlist finder still resolves it exactly as before.")]
    public async Task playlist_finder_without_a_regex_still_matches_on_exact_title()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p => p.EpisodeMatchRegex = string.Empty);
        var sharedTitle = _fixture.CreateTitle();
        var episodeLength = _fixture.CreateDuration();
        var videoId = _fixture.CreateYouTubeId();
        var episode = BuildEpisode(sharedTitle, episodeLength, DomainTestFixture.UtcDaysAgo(1));
        _durations[videoId] = episodeLength;
        var playlistItems = new List<PlaylistItem>
        {
            CreatePlaylistItem(videoId, sharedTitle, DomainTestFixture.UtcDaysAgo(1))
        };

        // Act
        var result = await PlaylistFinder.FindMatchingYouTubeVideo(
            episode, playlistItems, youTubePublishDelay: null, new IndexingContext(), podcast);

        // Assert
        result.Should().NotBeNull();
        result!.PlaylistItem!.GetVideoId().Should().Be(videoId);
    }

    [Fact(DisplayName =
        "When the podcast has an episode-match regex and the only search result states a different episode number, " +
        "the search-result finder rejects it even though its duration is identical.")]
    public async Task search_finder_rejects_video_with_a_different_regex_episode_number()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p => p.EpisodeMatchRegex = IncidentRegex);
        var episodeLength = _fixture.CreateDuration();
        var videoId = _fixture.CreateYouTubeId();
        var episode = BuildEpisode(AudioEpisode41Title, episodeLength, DomainTestFixture.UtcDaysAgo(1));
        _durations[videoId] = episodeLength;
        var searchResults = new List<SearchResult>
        {
            CreateSearchResult(videoId, VideoEpisode6Title, DomainTestFixture.UtcDaysAgo(1))
        };

        // Act
        var result = await SearchFinder.FindMatchingYouTubeVideo(
            episode, searchResults, youTubePublishDelay: null, new IndexingContext(), podcast);

        // Assert
        result.Should().BeNull();
    }

    [Fact(DisplayName =
        "When the regex gives the audio episode and the search result the same episodematch, the search-result " +
        "finder accepts it although it was uploaded months after the audio.")]
    public async Task search_finder_accepts_the_video_with_the_same_regex_episode_number_months_later()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p => p.EpisodeMatchRegex = IncidentRegex);
        var episodeLength = TimeSpan.FromSeconds(3437);
        var videoId = _fixture.CreateYouTubeId();
        var episode = BuildEpisode($"EP 6 {_fixture.CreateTitle()}", episodeLength, DomainTestFixture.UtcDaysAgo(200));
        _durations[videoId] = TimeSpan.FromSeconds(3409);
        var searchResults = new List<SearchResult>
        {
            CreateSearchResult(videoId, VideoEpisode6Title, DomainTestFixture.UtcDaysAgo(1))
        };

        // Act
        var result = await SearchFinder.FindMatchingYouTubeVideo(
            episode, searchResults, youTubePublishDelay: null, new IndexingContext(), podcast);

        // Assert
        result.Should().NotBeNull();
        result!.SearchResult!.Id.VideoId.Should().Be(videoId);
    }

    [Fact(DisplayName =
        "A same-numbered video that is far longer than the audio (a compilation or livestream replay of that number) " +
        "is rejected: the regex number is title evidence for the score, it does not bypass the duration or score gates.")]
    public async Task playlist_finder_rejects_a_much_longer_video_with_the_same_regex_number()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p => p.EpisodeMatchRegex = IncidentRegex);
        var videoId = _fixture.CreateYouTubeId();
        var episode = BuildEpisode(
            $"EP 6 {_fixture.CreateTitle()}", TimeSpan.FromMinutes(57), DomainTestFixture.UtcDaysAgo(200));
        _durations[videoId] = TimeSpan.FromHours(3);
        var playlistItems = new List<PlaylistItem>
        {
            CreatePlaylistItem(videoId, VideoEpisode6Title, DomainTestFixture.UtcDaysAgo(1))
        };

        // Act
        var result = await PlaylistFinder.FindMatchingYouTubeVideo(
            episode, playlistItems, youTubePublishDelay: null, new IndexingContext(), podcast);

        // Assert
        result.Should().BeNull();
    }

    [Fact(DisplayName =
        "A same-numbered video from another season that is shorter than the audio is rejected, even though the regex " +
        "says the numbers are equal: the duration gate still applies.")]
    public async Task playlist_finder_rejects_a_shorter_same_numbered_video_from_another_season()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p => p.EpisodeMatchRegex = IncidentRegex);
        var videoId = _fixture.CreateYouTubeId();
        var episode = BuildEpisode(
            $"EP 6 {_fixture.CreateTitle()}", TimeSpan.FromMinutes(57), DomainTestFixture.UtcDaysAgo(200));
        _durations[videoId] = TimeSpan.FromMinutes(30);
        var playlistItems = new List<PlaylistItem>
        {
            CreatePlaylistItem(videoId, VideoEpisode6Title, DomainTestFixture.UtcDaysAgo(400))
        };

        // Act
        var result = await PlaylistFinder.FindMatchingYouTubeVideo(
            episode, playlistItems, youTubePublishDelay: null, new IndexingContext(), podcast);

        // Assert
        result.Should().BeNull();
    }

    [Fact(DisplayName =
        "The same episode number does not override a conflicting part marker: \"EP 6 ... Part 2\" is not the video " +
        "of \"EP 6 ... Part 1\" even with identical duration and release.")]
    public async Task playlist_finder_rejects_a_conflicting_part_with_the_same_regex_number()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p => p.EpisodeMatchRegex = IncidentRegex);
        var episodeLength = _fixture.CreateDuration();
        var videoId = _fixture.CreateYouTubeId();
        var episode = BuildEpisode("EP 6 - Alpha topic Part 1", episodeLength, DomainTestFixture.UtcDaysAgo(1));
        _durations[videoId] = episodeLength;
        var playlistItems = new List<PlaylistItem>
        {
            CreatePlaylistItem(videoId, "EP 6 - Alpha topic Part 2", DomainTestFixture.UtcDaysAgo(1))
        };

        // Act
        var result = await PlaylistFinder.FindMatchingYouTubeVideo(
            episode, playlistItems, youTubePublishDelay: null, new IndexingContext(), podcast);

        // Assert
        result.Should().BeNull();
    }

    [Fact(DisplayName =
        "A same-numbered video far longer than the audio is rejected by the search-result finder too.")]
    public async Task search_finder_rejects_a_much_longer_video_with_the_same_regex_number()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p => p.EpisodeMatchRegex = IncidentRegex);
        var videoId = _fixture.CreateYouTubeId();
        var episode = BuildEpisode(
            $"EP 6 {_fixture.CreateTitle()}", TimeSpan.FromMinutes(57), DomainTestFixture.UtcDaysAgo(200));
        _durations[videoId] = TimeSpan.FromHours(3);
        var searchResults = new List<SearchResult>
        {
            CreateSearchResult(videoId, VideoEpisode6Title, DomainTestFixture.UtcDaysAgo(1))
        };

        // Act
        var result = await SearchFinder.FindMatchingYouTubeVideo(
            episode, searchResults, youTubePublishDelay: null, new IndexingContext(), podcast);

        // Assert
        result.Should().BeNull();
    }

    private EpisodeModel BuildEpisode(string title, TimeSpan length, DateTime release) =>
        _fixture.BuildEpisode()
            .Customize(e =>
            {
                e.Title = title;
                e.Length = length;
                e.ReleaseUtc = release;
            })
            .Create();

    private static PlaylistItem CreatePlaylistItem(string videoId, string title, DateTimeOffset publishedAt) =>
        new()
        {
            Snippet = new PlaylistItemSnippet
            {
                Title = title,
                ResourceId = new ResourceId { VideoId = videoId },
                PublishedAtDateTimeOffset = publishedAt
            }
        };

    private static SearchResult CreateSearchResult(string videoId, string title, DateTimeOffset publishedAt) =>
        new()
        {
            Id = new ResourceId { VideoId = videoId },
            Snippet = new SearchResultSnippet { Title = title, PublishedAtDateTimeOffset = publishedAt }
        };

    private static Google.Apis.YouTube.v3.Data.Video CreateCompletedVideo(string videoId, TimeSpan duration) =>
        new()
        {
            Id = videoId,
            ContentDetails = new VideoContentDetails { Duration = XmlConvert.ToString(duration) },
            Snippet = new VideoSnippet { LiveBroadcastContent = "none" }
        };
}
