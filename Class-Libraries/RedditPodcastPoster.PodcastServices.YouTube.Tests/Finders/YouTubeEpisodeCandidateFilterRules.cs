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

    [Fact(DisplayName =
        "The podcast's stored ids are read once per podcast for the resolver's lifetime: enriching two episodes of the " +
        "same podcast reads the repository once, and an id attached to a request episode after that read still counts.")]
    public async Task Resolver_reads_the_stored_ids_once_per_podcast()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p => p.YouTubePlaylistId = _fixture.CreateYouTubePlaylistId());
        var storedId = _fixture.CreateYouTubeId();
        var attachedLaterId = _fixture.CreateYouTubeId();
        var freeId = _fixture.CreateYouTubeId();
        var first = _fixture.BuildEpisode().Create();
        var second = _fixture.BuildEpisode().Create();
        var storedOwner = BuildEpisode(storedId);
        storedOwner.PodcastId = podcast.Id;
        var repository = new InMemoryEpisodeRepository();
        repository.Seed(storedOwner);
        _mocker.Use<IEpisodeRepository>(repository);
        var offered = SetUpPlaylist([storedId, attachedLaterId, freeId]);
        var sut = _mocker.CreateInstance<YouTubeItemResolver>();
        await sut.FindEpisode(new EnrichmentRequest(podcast, [first, second], first), new IndexingContext());
        EpisodeServicePresence.SetYouTubeIdentity(first, attachedLaterId);

        // Act
        await sut.FindEpisode(new EnrichmentRequest(podcast, [first, second], second), new IndexingContext());

        // Assert
        repository.ProjectedPodcastReads.Should().Be(1);
        offered()!.Select(x => x.GetVideoId()).Should().Equal(freeId);
    }

    [Fact(DisplayName = "Each podcast is read once: a second podcast adds exactly one more read.")]
    public async Task Resolver_reads_once_for_each_podcast()
    {
        // Arrange
        var firstPodcast = _fixture.CreatePodcast(p => p.YouTubePlaylistId = _fixture.CreateYouTubePlaylistId());
        var secondPodcast = _fixture.CreatePodcast(p => p.YouTubePlaylistId = _fixture.CreateYouTubePlaylistId());
        var episode = _fixture.BuildEpisode().Create();
        var repository = new InMemoryEpisodeRepository();
        _mocker.Use<IEpisodeRepository>(repository);
        SetUpPlaylist([_fixture.CreateYouTubeId()]);
        var sut = _mocker.CreateInstance<YouTubeItemResolver>();

        // Act
        await sut.FindEpisode(new EnrichmentRequest(firstPodcast, [episode], episode), new IndexingContext());
        await sut.FindEpisode(new EnrichmentRequest(secondPodcast, [episode], episode), new IndexingContext());
        await sut.FindEpisode(new EnrichmentRequest(firstPodcast, [episode], episode), new IndexingContext());

        // Assert
        repository.ProjectedPodcastReads.Should().Be(2);
    }

    [Fact(DisplayName = "With no candidate videos there is nothing to exclude, so the repository is not read.")]
    public async Task Resolver_does_not_read_when_there_are_no_candidates()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p => p.YouTubePlaylistId = _fixture.CreateYouTubePlaylistId());
        var episode = _fixture.BuildEpisode().Create();
        var repository = new InMemoryEpisodeRepository();
        _mocker.Use<IEpisodeRepository>(repository);
        SetUpPlaylist([]);
        var sut = _mocker.CreateInstance<YouTubeItemResolver>();

        // Act
        await sut.FindEpisode(new EnrichmentRequest(podcast, [episode], episode), new IndexingContext());

        // Assert
        repository.ProjectedPodcastReads.Should().Be(0);
    }

    [Fact(DisplayName =
        "A video carried only by a removed episode stays a candidate: a curator removing a duplicate row must not " +
        "block its video from the real episode.")]
    public async Task Resolver_keeps_a_video_carried_by_a_removed_episode()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p => p.YouTubePlaylistId = _fixture.CreateYouTubePlaylistId());
        var removedId = _fixture.CreateYouTubeId();
        var liveId = _fixture.CreateYouTubeId();
        var episode = _fixture.BuildEpisode().Create();
        var removedOwner = BuildEpisode(removedId);
        removedOwner.PodcastId = podcast.Id;
        removedOwner.Removed = true;
        var liveOwner = BuildEpisode(liveId);
        liveOwner.PodcastId = podcast.Id;
        var repository = new InMemoryEpisodeRepository();
        repository.Seed(removedOwner, liveOwner);
        _mocker.Use<IEpisodeRepository>(repository);
        var offered = SetUpPlaylist([removedId, liveId]);
        var sut = _mocker.CreateInstance<YouTubeItemResolver>();

        // Act
        await sut.FindEpisode(new EnrichmentRequest(podcast, [episode], episode), new IndexingContext());

        // Assert
        offered()!.Select(x => x.GetVideoId()).Should().Equal(removedId);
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

    [Theory(DisplayName =
        "A stored episode whose only YouTube link is services.youtube.url (a watch or youtu.be url, no ids.youtube) " +
        "still owns that video, so the resolver does not offer it as a candidate to another episode (#1677, #1824).")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Resolver_excludes_a_video_owned_by_a_stored_episode_through_its_url_only(bool shortUrl)
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p => p.YouTubePlaylistId = _fixture.CreateYouTubePlaylistId());
        var ownedId = _fixture.CreateYouTubeId();
        var freeId = _fixture.CreateYouTubeId();
        var episode = _fixture.BuildEpisode().Create();
        var storedOwner = BuildUrlOnlyEpisode(
            new Uri(shortUrl ? $"https://youtu.be/{ownedId}" : $"https://www.youtube.com/watch?v={ownedId}"));
        storedOwner.PodcastId = podcast.Id;
        var repository = new InMemoryEpisodeRepository();
        repository.Seed(storedOwner);
        _mocker.Use<IEpisodeRepository>(repository);
        var offered = SetUpPlaylist([ownedId, freeId]);
        var sut = _mocker.CreateInstance<YouTubeItemResolver>();

        // Act
        await sut.FindEpisode(new EnrichmentRequest(podcast, [episode], episode), new IndexingContext());

        // Assert
        offered()!.Select(x => x.GetVideoId()).Should().Equal(freeId);
    }

    [Fact(DisplayName =
        "When a stored episode has both ids.youtube and a services.youtube.url for another video, only the id counts " +
        "as owned, and a blank or non-video url owns nothing and does not throw (#1677, #1824).")]
    public async Task Resolver_prefers_the_stored_id_and_tolerates_unparseable_urls()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p => p.YouTubePlaylistId = _fixture.CreateYouTubePlaylistId());
        var idOwned = _fixture.CreateYouTubeId();
        var urlOnlyOther = _fixture.CreateYouTubeId();
        var episode = _fixture.BuildEpisode().Create();
        var both = BuildEpisode(idOwned);
        both.Services = new Dictionary<string, RedditPodcastPoster.Models.Services.ServiceLink>(StringComparer.Ordinal)
        {
            [ServiceKeys.YouTube] = new() { Url = new Uri($"https://www.youtube.com/watch?v={urlOnlyOther}") }
        };
        both.PodcastId = podcast.Id;
        var playlistUrl = BuildUrlOnlyEpisode(new Uri("https://www.youtube.com/playlist?list=PLabcdef"));
        playlistUrl.PodcastId = podcast.Id;
        var repository = new InMemoryEpisodeRepository();
        repository.Seed(both, playlistUrl);
        _mocker.Use<IEpisodeRepository>(repository);
        var offered = SetUpPlaylist([idOwned, urlOnlyOther]);
        var sut = _mocker.CreateInstance<YouTubeItemResolver>();

        // Act
        await sut.FindEpisode(new EnrichmentRequest(podcast, [episode], episode), new IndexingContext());

        // Assert
        offered()!.Select(x => x.GetVideoId()).Should().Equal(urlOnlyOther);
    }

    private EpisodeModel BuildUrlOnlyEpisode(Uri url)
    {
        var episode = _fixture.BuildEpisode().Create();
        EpisodeServicePresence.SetYouTubeIdentity(episode, null);
        episode.Services = new Dictionary<string, RedditPodcastPoster.Models.Services.ServiceLink>(StringComparer.Ordinal)
        {
            [ServiceKeys.YouTube] = new() { Url = url }
        };
        return episode;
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
                RedditPodcastPoster.Models.Podcasts.PodcastBase? _) => offered = items)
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
