using System.Xml;
using FluentAssertions;
using Google.Apis.YouTube.v3.Data;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.Matching;
using RedditPodcastPoster.Episodes.TestSupport;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using EpisodeDocument = RedditPodcastPoster.Models.Episodes.Episode;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.YouTube.Channel;
using RedditPodcastPoster.PodcastServices.YouTube.ChannelSnippets;
using RedditPodcastPoster.PodcastServices.YouTube.Clients;
using RedditPodcastPoster.PodcastServices.YouTube.Models;
using RedditPodcastPoster.PodcastServices.YouTube.Services;
using RedditPodcastPoster.PodcastServices.YouTube.Thumbnails;
using RedditPodcastPoster.PodcastServices.YouTube.Video;

namespace RedditPodcastPoster.PodcastServices.YouTube.Tests.BusinessRules.Services;

/// <summary>
/// #1608: YouTubeUrlCategoriser.Resolve (MatchOtherServices) must still resolve a YouTube upload that is already linked on a podcast
/// which has no Apple show id and no Spotify show id. Filtering to unassigned-only made that upload
/// invisible, so submitting Apple or Spotify created a duplicate instead of enriching.
/// </summary>
public class YouTubeUrlCategoriserAlreadyAssignedMatchRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly Dictionary<string, TimeSpan> _durations = new(StringComparer.Ordinal);

    public YouTubeUrlCategoriserAlreadyAssignedMatchRules()
    {
        _mocker.Use(EpisodeDomainTestServices.CreatePlatformMatcher());
        _mocker.Use<IPlaylistItemFinder>(_mocker.CreateInstance<PlaylistItemFinder>());
        _mocker.GetMock<IYouTubeChannelReleaseBandSearch>()
            .Setup(x => x.Search(
                It.IsAny<string>(),
                It.IsAny<DateTimeOffset>(),
                It.IsAny<DateTimeOffset>(),
                It.IsAny<IndexingContext>()))
            .ReturnsAsync(new List<SearchResult>());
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
                IEnumerable<string> ids,
                IndexingContext _,
                bool withSnippets,
                bool _,
                bool _) =>
                ids.Where(id => _durations.ContainsKey(id))
                    .Select(id => CreateVideo(id, _durations[id], withSnippets))
                    .ToList());
        _mocker.GetMock<IYouTubeThumbnailResolver>()
            .Setup(x => x.GetImageUrlAsync(
                It.IsAny<Google.Apis.YouTube.v3.Data.Video?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((Google.Apis.YouTube.v3.Data.Video? video, CancellationToken _) =>
                video?.Snippet is null ? null : _fixture.Create<Uri>());
        _mocker.GetMock<ITolerantYouTubeChannelService>()
            .Setup(x => x.GetChannel(
                It.IsAny<YouTubeChannelId>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<bool>(),
                It.IsAny<bool>(),
                It.IsAny<bool>()))
            .ReturnsAsync(new Google.Apis.YouTube.v3.Data.Channel
            {
                Snippet = new ChannelSnippet { Description = _fixture.CreateTitle() },
                ContentOwnerDetails = new ChannelContentOwnerDetails
                {
                    ContentOwner = _fixture.CreateTitle()
                }
            });
    }

    [Fact(DisplayName =
        "When Spotify submit MatchOtherServices finds a YouTube upload already assigned to the only episode " +
        "of a podcast with no Apple show id and no Spotify show id (same title, release and duration), " +
        "Resolve returns that video id instead of null, so submit can enrich the episode (#1608).")]
    public async Task spotify_submit_resolve_returns_already_assigned_youtube_match_when_show_ids_are_missing()
    {
        // Arrange
        var title = _fixture.CreateTitle();
        var length = TimeSpan.FromMinutes(45);
        var (podcast, youtubeOnly, videoId, criteria) = ArrangeAlreadyAssignedUpload(title, length, length);

        // Act
        var result = await _mocker.CreateInstance<YouTubeUrlCategoriser>()
            .Resolve(criteria, podcast, [youtubeOnly], new IndexingContext());

        // Assert
        podcast.AppleId.Should().BeNull();
        podcast.SpotifyId.Should().BeNullOrEmpty();
        result.Should().NotBeNull();
        result!.EpisodeId.Should().Be(videoId);
    }

    [Fact(DisplayName =
        "When Apple submit MatchOtherServices finds a YouTube upload already assigned to the only episode " +
        "of a podcast with no Apple show id and no Spotify show id (same title, release and duration), " +
        "Resolve returns that video id instead of null, so submit enriches instead of creating a duplicate (#1608).")]
    public async Task apple_submit_resolve_returns_already_assigned_youtube_match_when_show_ids_are_missing()
    {
        // Arrange
        var title = _fixture.CreateTitle();
        var length = TimeSpan.FromMinutes(45);
        var release = DomainTestFixture.UtcAtTime(-1, TimeSpan.FromHours(14));
        var (podcast, youtubeOnly, videoId, criteria) =
            ArrangeAlreadyAssignedUpload(title, length, length, release);

        // Act
        var result = await _mocker.CreateInstance<YouTubeUrlCategoriser>()
            .Resolve(criteria, podcast, [youtubeOnly], new IndexingContext());

        // Assert
        podcast.AppleId.Should().BeNull();
        podcast.SpotifyId.Should().BeNullOrEmpty();
        result.Should().NotBeNull();
        result!.EpisodeId.Should().Be(videoId);
    }

    [Fact(DisplayName =
        "When the release band contains an unassigned upload and an already-assigned upload that both match " +
        "the submitted episode, Resolve returns the unassigned video id, because a new upload must not be " +
        "attached to an episode that already has its own video (#1608).")]
    public async Task resolve_prefers_unassigned_upload_over_already_assigned_match()
    {
        // Arrange
        var title = _fixture.CreateTitle();
        var length = TimeSpan.FromMinutes(45);
        var channelId = _fixture.CreateYouTubeChannelId();
        var unassignedVideoId = _fixture.CreateYouTubeId();
        var release = DomainTestFixture.UtcDateDaysAgo(1);
        var published = new DateTimeOffset(release);
        var podcast = PodcastWithoutShowIds(channelId);
        var youtubeOnly = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast, release, length, title);
        var assignedVideoId = EpisodeServicePresence.YouTubeEpisodeId(youtubeOnly)!;
        _durations[assignedVideoId] = length;
        _durations[unassignedVideoId] = length;
        _mocker.GetMock<IYouTubeChannelReleaseBandSearch>()
            .Setup(x => x.Search(
                channelId,
                It.IsAny<DateTimeOffset>(),
                It.IsAny<DateTimeOffset>(),
                It.IsAny<IndexingContext>()))
            .ReturnsAsync([
                CreateSearchResult(assignedVideoId, channelId, title, published),
                CreateSearchResult(unassignedVideoId, channelId, title, published)
            ]);
        var criteria = Criteria(podcast, title, release, length);

        // Act
        var result = await _mocker.CreateInstance<YouTubeUrlCategoriser>()
            .Resolve(criteria, podcast, [youtubeOnly], new IndexingContext());

        // Assert
        result.Should().NotBeNull();
        result!.EpisodeId.Should().Be(unassignedVideoId);
    }

    [Fact(DisplayName =
        "When the only upload in the release band is already assigned but its title and duration are a " +
        "different episode, Resolve returns null, because an Apple or Spotify submit must not enrich the " +
        "wrong YouTube episode (#1608).")]
    public async Task resolve_does_not_return_already_assigned_upload_for_a_different_episode()
    {
        // Arrange
        var submittedTitle = _fixture.CreateTitle();
        var otherTitle = _fixture.CreateTitleNotContainedIn(submittedTitle);
        var (podcast, youtubeOnly, _, criteria) = ArrangeAlreadyAssignedUpload(
            otherTitle,
            TimeSpan.FromMinutes(10),
            TimeSpan.FromMinutes(60),
            criteriaTitle: submittedTitle);

        // Act
        var result = await _mocker.CreateInstance<YouTubeUrlCategoriser>()
            .Resolve(criteria, podcast, [youtubeOnly], new IndexingContext());

        // Assert
        result.Should().BeNull();
    }

    private (Podcast Podcast, EpisodeDocument Episode, string VideoId, PodcastServiceSearchCriteria Criteria)
        ArrangeAlreadyAssignedUpload(
            string uploadTitle,
            TimeSpan uploadLength,
            TimeSpan submittedLength,
            DateTime? release = null,
            string? criteriaTitle = null)
    {
        var channelId = _fixture.CreateYouTubeChannelId();
        var episodeRelease = release ?? DomainTestFixture.UtcDateDaysAgo(1);
        var published = new DateTimeOffset(episodeRelease);
        var podcast = PodcastWithoutShowIds(channelId);
        var youtubeOnly = _fixture.CreateStoredEpisodeWithYouTubeOnly(
            podcast, episodeRelease, uploadLength, uploadTitle);
        var videoId = EpisodeServicePresence.YouTubeEpisodeId(youtubeOnly)!;
        _durations[videoId] = uploadLength;
        _mocker.GetMock<IYouTubeChannelReleaseBandSearch>()
            .Setup(x => x.Search(
                channelId,
                It.IsAny<DateTimeOffset>(),
                It.IsAny<DateTimeOffset>(),
                It.IsAny<IndexingContext>()))
            .ReturnsAsync([CreateSearchResult(videoId, channelId, uploadTitle, published)]);
        var criteria = Criteria(podcast, criteriaTitle ?? uploadTitle, episodeRelease, submittedLength);
        return (podcast, youtubeOnly, videoId, criteria);
    }

    private Podcast PodcastWithoutShowIds(string channelId) =>
        _fixture.CreatePodcast(p =>
        {
            p.AppleId = null;
            p.SpotifyId = string.Empty;
            p.YouTubeChannelId = channelId;
            p.YouTubePlaylistId = string.Empty;
            p.YouTubePublicationOffset = 0;
        });

    private PodcastServiceSearchCriteria Criteria(
        Podcast podcast,
        string title,
        DateTime release,
        TimeSpan length) =>
        new(
            ShowName: podcast.Name,
            ShowDescription: _fixture.CreateTitle(),
            Publisher: _fixture.CreateTitle(),
            EpisodeTitle: title,
            EpisodeDescription: _fixture.CreateTitle(),
            Release: release,
            Duration: length);

    private static SearchResult CreateSearchResult(
        string videoId,
        string channelId,
        string title,
        DateTimeOffset published) =>
        new()
        {
            Id = new ResourceId { VideoId = videoId, Kind = "youtube#video" },
            Snippet = new SearchResultSnippet
            {
                Title = title,
                Description = title,
                ChannelId = channelId,
                ChannelTitle = channelId,
                PublishedAtDateTimeOffset = published
            }
        };

    private static Google.Apis.YouTube.v3.Data.Video CreateVideo(
        string videoId,
        TimeSpan length,
        bool withSnippets) =>
        new()
        {
            Id = videoId,
            Snippet = withSnippets ? new VideoSnippet { Title = videoId } : null,
            ContentDetails = new VideoContentDetails
            {
                Duration = XmlConvert.ToString(length),
                ContentRating = new ContentRating()
            }
        };
}
