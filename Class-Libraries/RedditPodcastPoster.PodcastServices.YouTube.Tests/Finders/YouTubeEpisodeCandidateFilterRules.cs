using FluentAssertions;
using Google.Apis.YouTube.v3.Data;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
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
        "A video id carried by another episode of the podcast is excluded; the enriched episode's own id and " +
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
        var owned = YouTubeEpisodeCandidateFilter.OwnedByOtherEpisodes(episode, [episode, other]);

        // Act
        var kept = YouTubeEpisodeCandidateFilter.ExcludeOwned(owned, candidates, x => x);

        // Assert
        kept.Should().Equal(ownId, freeId);
    }

    [Fact(DisplayName = "When no other episode owns a candidate, the same list instance is returned unchanged.")]
    public void Nothing_owned_returns_the_same_list()
    {
        // Arrange
        var episode = BuildEpisode(_fixture.CreateYouTubeId());
        var candidates = new List<string> { _fixture.CreateYouTubeId() };
        var owned = YouTubeEpisodeCandidateFilter.OwnedByOtherEpisodes(episode, [episode]);

        // Act
        var kept = YouTubeEpisodeCandidateFilter.ExcludeOwned(owned, candidates, x => x);

        // Assert
        kept.Should().BeSameAs(candidates);
    }

    [Fact(DisplayName =
        "The resolver excludes a video owned by a stored episode of the podcast even when that episode is not in the " +
        "request's episode list, so the exclusion covers the whole podcast.")]
    public async Task Resolver_excludes_videos_owned_by_stored_episodes_missing_from_the_request()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p => p.YouTubePlaylistId = _fixture.CreateYouTubePlaylistId());
        var ownedId = _fixture.CreateYouTubeId();
        var freeId = _fixture.CreateYouTubeId();
        var episode = _fixture.BuildEpisode().Create();
        var storedOwner = BuildEpisode(ownedId);
        storedOwner.PodcastId = podcast.Id;
        var repository = new InMemoryEpisodeRepository();
        repository.Seed(storedOwner);
        _mocker.Use<IEpisodeRepository>(repository);
        var offered = SetUpPlaylist([ownedId, freeId]);
        var sut = _mocker.CreateInstance<YouTubeItemResolver>();

        // Act
        await sut.FindEpisode(new EnrichmentRequest(podcast, [episode], episode), new IndexingContext());

        // Assert
        offered().Should().NotBeNull();
        offered()!.Select(x => x.GetVideoId()).Should().Equal(freeId);
    }

    [Fact(DisplayName =
        "A video held by the enriched episode itself, or by an episode of a different podcast, stays a candidate.")]
    public async Task Resolver_keeps_own_and_other_podcasts_videos()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p => p.YouTubePlaylistId = _fixture.CreateYouTubePlaylistId());
        var ownId = _fixture.CreateYouTubeId();
        var otherPodcastId = _fixture.CreateYouTubeId();
        var episode = BuildEpisode(ownId);
        episode.PodcastId = podcast.Id;
        var elsewhere = BuildEpisode(otherPodcastId);
        var repository = new InMemoryEpisodeRepository();
        repository.Seed(episode, elsewhere);
        _mocker.Use<IEpisodeRepository>(repository);
        var offered = SetUpPlaylist([ownId, otherPodcastId]);
        var sut = _mocker.CreateInstance<YouTubeItemResolver>();

        // Act
        await sut.FindEpisode(new EnrichmentRequest(podcast, [episode], episode), new IndexingContext());

        // Assert
        offered()!.Select(x => x.GetVideoId()).Should().Equal(ownId, otherPodcastId);
    }

    [Theory(DisplayName =
        "With an episode-match regex, a candidate whose number differs, or whose part marker conflicts, is dropped; " +
        "a candidate with the same number, or no number, stays.")]
    [InlineData("EP 6 - Alpha topic", "EP 41 - Beta topic", false)]
    [InlineData("EP 6 - Alpha topic Part 1", "EP 6 - Alpha topic Part 2", false)]
    [InlineData("EP 6 - Alpha topic", "ep 06: Alpha topic", true)]
    [InlineData("EP 6 - Alpha topic", "A video with no number", true)]
    public void With_a_regex_conflicting_numbers_are_dropped(string audioTitle, string videoTitle, bool kept)
    {
        // Arrange
        var episode = _fixture.BuildEpisode().Customize(e => e.Title = audioTitle).Create();
        var regex = EpisodeMatchRegexes.TryCreate(@"(?i)\b(?:ep|episode)\s*#?\s*(?'episodematch'\d+)");
        var candidates = new List<string> { videoTitle };

        // Act
        var result = YouTubeEpisodeCandidateFilter.ExcludeConflictingEpisodeNumbers(
            episode, regex, candidates, x => x);

        // Assert
        result.Any().Should().Be(kept);
    }

    [Fact(DisplayName =
        "Without an episode-match regex nothing is dropped by number: those podcasts keep their existing matching, " +
        "even when the titles carry different episode numbers.")]
    public void Without_a_regex_nothing_is_dropped()
    {
        // Arrange
        var episode = _fixture.BuildEpisode().Customize(e => e.Title = "EP 6 - Alpha topic").Create();
        var candidates = new List<string> { "EP 41 - Beta topic" };

        // Act
        var result = YouTubeEpisodeCandidateFilter.ExcludeConflictingEpisodeNumbers(
            episode, episodeMatchRegex: null, candidates, x => x);

        // Assert
        result.Should().BeSameAs(candidates);
    }

    private Func<IList<PlaylistItem>?> SetUpPlaylist(IEnumerable<string> videoIds)
    {
        var playlistItems = videoIds.Select(CreatePlaylistItem).ToList();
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
        return () => offered;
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
