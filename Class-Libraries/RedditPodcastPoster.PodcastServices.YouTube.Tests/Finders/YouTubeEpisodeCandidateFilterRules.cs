using FluentAssertions;
using Google.Apis.YouTube.v3.Data;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.YouTube.Extensions;
using RedditPodcastPoster.PodcastServices.YouTube.Models;
using RedditPodcastPoster.PodcastServices.YouTube.Playlist;
using RedditPodcastPoster.PodcastServices.YouTube.Resolvers;
using RedditPodcastPoster.PodcastServices.YouTube.Services;
using EpisodeModel = RedditPodcastPoster.Models.Episodes.Episode;

namespace RedditPodcastPoster.PodcastServices.YouTube.Tests.Finders;

/// <summary>#1675: one YouTube video is one episode, and a video with another episode's number is not a candidate.</summary>
public class YouTubeEpisodeCandidateFilterRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    [Fact(DisplayName =
        "A video id already carried by another episode of the podcast is excluded; the enriched episode's own id and " +
        "unowned ids stay.")]
    public void Videos_owned_by_other_episodes_are_excluded()
    {
        // Arrange
        var ownedId = _fixture.CreateYouTubeId();
        var ownId = _fixture.CreateYouTubeId();
        var freeId = _fixture.CreateYouTubeId();
        var episode = BuildEpisode(ownId);
        var other = BuildEpisode(ownedId);
        var candidates = new List<string> { ownedId, ownId, freeId };

        // Act
        var kept = YouTubeEpisodeCandidateFilter.ExcludeOwnedByOtherEpisodes(
            episode, [episode, other], candidates, x => x);

        // Assert
        kept.Should().Equal(ownId, freeId);
    }

    [Fact(DisplayName = "When no other episode owns a candidate, the same list instance is returned unchanged.")]
    public void Nothing_owned_returns_the_same_list()
    {
        // Arrange
        var episode = BuildEpisode(_fixture.CreateYouTubeId());
        var candidates = new List<string> { _fixture.CreateYouTubeId() };

        // Act
        var kept = YouTubeEpisodeCandidateFilter.ExcludeOwnedByOtherEpisodes(
            episode, [episode], candidates, x => x);

        // Assert
        kept.Should().BeSameAs(candidates);
    }

    [Fact(DisplayName =
        "Enriching a podcast with a playlist, the resolver does not offer the finder a video that another episode " +
        "of the podcast already carries.")]
    public async Task Resolver_excludes_videos_owned_by_other_episodes_from_the_playlist_finder()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p => p.YouTubePlaylistId = _fixture.CreateYouTubePlaylistId());
        var ownedId = _fixture.CreateYouTubeId();
        var freeId = _fixture.CreateYouTubeId();
        var episode = _fixture.BuildEpisode().Create();
        var owner = BuildEpisode(ownedId);
        var playlistItems = new List<PlaylistItem> { CreatePlaylistItem(ownedId), CreatePlaylistItem(freeId) };
        _mocker.GetMock<ICachedTolerantYouTubePlaylistService>()
            .Setup(x => x.GetPlaylistVideoSnippets(
                It.IsAny<YouTubePlaylistId>(), It.IsAny<IndexingContext>(), It.IsAny<bool>(), It.IsAny<PlaylistOrder?>()))
            .ReturnsAsync(new GetPlaylistVideoSnippetsResponse(playlistItems));
        IList<PlaylistItem>? offered = null;
        _mocker.GetMock<IPlaylistItemFinder>()
            .Setup(x => x.FindMatchingYouTubeVideo(
                It.IsAny<EpisodeModel>(), It.IsAny<IList<PlaylistItem>>(), It.IsAny<TimeSpan?>(),
                It.IsAny<IndexingContext>(), It.IsAny<RedditPodcastPoster.Models.Podcasts.Podcast?>()))
            .Callback((EpisodeModel _, IList<PlaylistItem> items, TimeSpan? _, IndexingContext _,
                RedditPodcastPoster.Models.Podcasts.Podcast? _) => offered = items)
            .ReturnsAsync((FindEpisodeResponse?)null);
        var sut = _mocker.CreateInstance<YouTubeItemResolver>();

        // Act
        await sut.FindEpisode(new EnrichmentRequest(podcast, [episode, owner], episode), new IndexingContext());

        // Assert
        offered.Should().NotBeNull();
        offered!.Select(x => x.GetVideoId()).Should().Equal(freeId);
    }

    private EpisodeModel BuildEpisode(string youTubeId)
    {
        var episode = _fixture.BuildEpisode().Create();
        EpisodeServicePresence.SetYouTubeIdentity(episode, youTubeId);
        return episode;
    }

    private static PlaylistItem CreatePlaylistItem(string videoId) =>
        new()
        {
            Snippet = new PlaylistItemSnippet
            {
                Title = videoId,
                ResourceId = new ResourceId { VideoId = videoId }
            }
        };
}
