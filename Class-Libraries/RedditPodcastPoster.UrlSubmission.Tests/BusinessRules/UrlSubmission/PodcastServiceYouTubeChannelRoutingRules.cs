using FluentAssertions;
using Google.Apis.YouTube.v3.Data;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.YouTube.Clients;
using RedditPodcastPoster.PodcastServices.YouTube.Playlist;
using RedditPodcastPoster.PodcastServices.YouTube.Video;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.UrlSubmission.Tests.Support;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>
/// Which podcast owns a YouTube video when several podcasts (and maybe a news organisation or TV show) share its
/// channel, e.g. Electoral Dysfunction on the Sky News channel. Synthetic ids only.
/// </summary>
public class PodcastServiceYouTubeChannelRoutingRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private string _channelId;
    private string _channelTitle;
    private readonly string _videoId;
    private readonly Uri _url;

    public PodcastServiceYouTubeChannelRoutingRules()
    {
        _mocker.Use<IPodcastRepository>(new InMemoryPodcastRepository());
        _mocker.Use(NonPodcastSubmitAdapterResolverSupport.Create());
        // Mirror YouTubePlaylistMembership.IsVideoInPlaylist short-circuits so channel-wide / malformed paths
        // match production when the membership dependency is mocked.
        _mocker.GetMock<IYouTubePlaylistMembership>()
            .Setup(x => x.IsVideoInPlaylist(
                It.IsAny<IYouTubeServiceWrapper>(),
                It.Is<string?>(id => string.IsNullOrWhiteSpace(id)),
                It.IsAny<Uri>(),
                It.IsAny<bool>()))
            .ReturnsAsync(true);
        _mocker.GetMock<IYouTubePlaylistMembership>()
            .Setup(x => x.IsVideoInPlaylist(
                It.IsAny<IYouTubeServiceWrapper>(),
                It.Is<string?>(id => !string.IsNullOrWhiteSpace(id) && !YouTubePlaylistIdFormat.IsValid(id)),
                It.IsAny<Uri>(),
                It.IsAny<bool>()))
            .ReturnsAsync(false);
        _channelId = _fixture.CreateYouTubeChannelId();
        _channelTitle = _fixture.CreateTitle();
        _videoId = _fixture.CreateYouTubeId();
        _url = new Uri($"https://www.youtube.com/watch?v={_videoId}");
        UseChannel(_channelId);
    }

    private void UseChannel(string channelId)
    {
        _channelId = channelId;
        _mocker.GetMock<IYouTubeVideoService>()
            .Setup(x => x.GetVideoContentDetails(It.IsAny<IYouTubeServiceWrapper>(),
                It.Is<IEnumerable<string>>(ids => ids.Contains(_videoId)), It.IsAny<IndexingContext>(), true, false,
                false))
            .ReturnsAsync(new List<Video>
            {
                new() { Id = _videoId, Snippet = new VideoSnippet { ChannelId = channelId, ChannelTitle = _channelTitle } }
            });
    }

    private async Task<Podcast> AddPodcast(string? playlistId, bool removed = false, string? name = null)
    {
        var podcast = _fixture.CreatePodcast(p =>
        {
            if (name != null)
            {
                p.Name = name;
            }

            p.YouTubeChannelId = _channelId;
            p.YouTubePlaylistId = playlistId!;
            p.Removed = removed ? true : null;
        });
        await _mocker.Get<IPodcastRepository>().Save(podcast);
        return podcast;
    }

    private void InPlaylist(string playlistId, bool? contains) =>
        _mocker.GetMock<IYouTubePlaylistMembership>()
            .Setup(x => x.IsVideoInPlaylist(
                It.IsAny<IYouTubeServiceWrapper>(), playlistId, It.IsAny<Uri>(), It.IsAny<bool>()))
            .ReturnsAsync(contains);

    private void VerifyContains(string playlistId, Times times) =>
        _mocker.GetMock<IYouTubePlaylistMembership>()
            .Verify(x => x.IsVideoInPlaylist(
                It.IsAny<IYouTubeServiceWrapper>(), playlistId, It.IsAny<Uri>(), It.IsAny<bool>()), times);

    private NewsOrganisation ChannelClaimedBy(string? parentPlaylistId)
    {
        var organisation = new NewsOrganisation(_fixture.CreateTitle())
        {
            Indexing = new CatalogueIndexingSource { YouTubeChannelId = _channelId, YouTubePlaylistId = parentPlaylistId }
        };
        _mocker.GetMock<ICatalogueParentLookup>()
            .Setup(x => x.FindByOwner(
                It.Is<EpisodeUrlOwnerIds>(ids => ids.YouTubeChannelId == _channelId),
                It.IsAny<Uri>(),
                It.IsAny<IndexingContext>()))
            .ReturnsAsync(CatalogueParentMatch.For(organisation));
        return organisation;
    }

    /// <summary>
    /// Desk news organisation that already claims the channel id (main or additional) — FindByOwner hits.
    /// Programme clips on a show playlist channel go here (#1609: 9 News Australia + @ACurrentAffair9).
    /// </summary>
    private NewsOrganisation DeskClaimsChannel() => ChannelClaimedBy(null);

    [Fact(DisplayName =
        "When podcasts share a channel, the podcast whose playlist contains the video owns it, not a channel-wide podcast on the same channel.")]
    public async Task playlist_member_beats_channel_wide_podcast()
    {
        // Arrange
        var channelWide = await AddPodcast(string.Empty);
        var playlistA = _fixture.CreateYouTubePlaylistId();
        var playlistB = _fixture.CreateYouTubePlaylistId();
        await AddPodcast(playlistA);
        var owner = await AddPodcast(playlistB);
        InPlaylist(playlistA, false);
        InPlaylist(playlistB, true);
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var result = await sut.GetEpisodeUrlOwner(_url, new IndexingContext());

        // Assert
        result.Podcast!.Id.Should().Be(owner.Id);
        result.Podcast.Id.Should().NotBe(channelWide.Id);
    }

    [Theory(DisplayName =
        "A null youtube-playlist-id is channel-wide exactly like an empty one: it is never treated as a playlist podcast.")]
    [InlineData(null)]
    [InlineData("")]
    public async Task null_and_empty_playlist_are_channel_wide(string? blank)
    {
        // Arrange
        var channelWide = await AddPodcast(blank);
        var playlist = _fixture.CreateYouTubePlaylistId();
        await AddPodcast(playlist);
        InPlaylist(playlist, false);
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var result = await sut.GetEpisodeUrlOwner(_url, new IndexingContext());

        // Assert
        result.Podcast!.Id.Should().Be(channelWide.Id);
    }

    [Fact(DisplayName =
        "A news organisation or TV show that claims the channel channel-wide beats a channel-wide podcast on it: the owner podcast is null so the router picks the parent.")]
    public async Task channel_wide_parent_beats_channel_wide_podcast()
    {
        // Arrange
        await AddPodcast(string.Empty);
        ChannelClaimedBy(null);
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var result = await sut.GetEpisodeUrlOwner(_url, new IndexingContext());

        // Assert
        result.Podcast.Should().BeNull();
        result.Ids.YouTubeChannelId.Should().Be(_channelId);
    }

    [Fact(DisplayName =
        "When every podcast on the channel has a playlist and none contains the video, the news organisation or TV show claiming the channel gets it.")]
    public async Task all_playlist_podcasts_miss_falls_to_parent()
    {
        // Arrange
        var playlistA = _fixture.CreateYouTubePlaylistId();
        var playlistB = _fixture.CreateYouTubePlaylistId();
        await AddPodcast(playlistA);
        await AddPodcast(playlistB);
        InPlaylist(playlistA, false);
        InPlaylist(playlistB, false);
        ChannelClaimedBy(null);
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var result = await sut.GetEpisodeUrlOwner(_url, new IndexingContext());

        // Assert
        result.Podcast.Should().BeNull();
    }

    [Fact(DisplayName =
        "Shared channel (#1609): when the only playlist-scoped podcast misses and the desk news organisation already claims the channel id, the video goes to that desk, because programme clips must not stay on the show podcast.")]
    public async Task single_playlist_podcast_miss_goes_to_desk_that_claims_channel()
    {
        // Arrange
        var playlist = _fixture.CreateYouTubePlaylistId();
        var show = await AddPodcast(playlist);
        InPlaylist(playlist, false);
        var desk = DeskClaimsChannel();
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var result = await sut.GetEpisodeUrlOwner(_url, new IndexingContext());

        // Assert
        result.Podcast.Should().BeNull();
        result.Parent!.Kind.Should().Be(CatalogueParentKind.NewsOrganisation);
        result.Parent.Parent.Id.Should().Be(desk.Id);
        result.Parent.Parent.Id.Should().NotBe(show.Id);
        result.ChannelRouteDecided.Should().BeTrue();
        VerifyContains(playlist, Times.Once());
    }

    [Fact(DisplayName =
        "Shared channel (#1609): when the only playlist-scoped podcast contains the video, it stays with that podcast even if a desk claims the channel id, because show episodes are not programme clips.")]
    public async Task single_playlist_podcast_hit_stays_despite_desk_channel_claim()
    {
        // Arrange
        var playlist = _fixture.CreateYouTubePlaylistId();
        var show = await AddPodcast(playlist);
        InPlaylist(playlist, true);
        var desk = DeskClaimsChannel();
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var result = await sut.GetEpisodeUrlOwner(_url, new IndexingContext());

        // Assert
        result.Podcast!.Id.Should().Be(show.Id);
        result.Parent.Should().BeNull();
        result.Podcast.Id.Should().NotBe(desk.Id);
        VerifyContains(playlist, Times.Once());
    }

    [Fact(DisplayName =
        "Shared channel through the router (#1609): when the only playlist-scoped podcast misses and the desk claims the channel id, the router files under that desk — not a same-named foreign org via channel title.")]
    public async Task router_sends_playlist_miss_to_desk_that_claims_channel()
    {
        // Arrange
        var playlist = _fixture.CreateYouTubePlaylistId();
        await AddPodcast(playlist);
        InPlaylist(playlist, false);
        var desk = DeskClaimsChannel();
        _mocker.Use<IPodcastService>(_mocker.CreateInstance<PodcastService>());
        var router = _mocker.CreateInstance<EpisodeUrlRouter>();

        // Act
        var route = await router.RouteByOwner(_url, new IndexingContext());

        // Assert
        route.Podcast.Should().BeNull();
        route.Parent!.Kind.Should().Be(CatalogueParentKind.NewsOrganisation);
        route.Parent.Parent.Id.Should().Be(desk.Id);
    }

    [Fact(DisplayName =
        "Shared channel (#1609 rejected title fallback): when the only playlist-scoped podcast misses and no parent claims the channel id, the podcast keeps the URL — do not file under an unclaimed org that merely shares the channel title (US A Current Affair vs Nine).")]
    public async Task single_playlist_podcast_miss_without_channel_claim_stays_on_podcast()
    {
        // Arrange
        var playlist = _fixture.CreateYouTubePlaylistId();
        var show = await AddPodcast(playlist);
        InPlaylist(playlist, false);
        _mocker.GetMock<ICatalogueParentLookup>()
            .Setup(x => x.FindByOwner(
                It.Is<EpisodeUrlOwnerIds>(ids => ids.YouTubeChannelId == _channelId),
                It.IsAny<Uri>(),
                It.IsAny<IndexingContext>()))
            .ReturnsAsync((CatalogueParentMatch?)null);
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var result = await sut.GetEpisodeUrlOwner(_url, new IndexingContext());

        // Assert
        result.Podcast!.Id.Should().Be(show.Id);
        result.Parent.Should().BeNull();
        _mocker.GetMock<ICatalogueParentLookup>()
            .Verify(x => x.FindUnclaimedByYouTubeChannelTitle(It.IsAny<string>()), Times.Never);
    }

    [Fact(DisplayName =
        "FindOwningParent (#1609): when FindByOwner misses and a foreign unclaimed org shares the channel title, " +
        "FindOwningParent returns null and never calls FindUnclaimedByYouTubeChannelTitle — title matching must " +
        "not file under a namesake when desk data has no channel-id claim.")]
    public async Task find_owning_parent_never_files_via_channel_title_when_no_owner()
    {
        // Arrange
        var foreignTitle = _channelTitle;
        _mocker.GetMock<ICatalogueParentLookup>()
            .Setup(x => x.FindByOwner(
                It.Is<EpisodeUrlOwnerIds>(ids => ids.YouTubeChannelId == _channelId),
                It.IsAny<Uri>(),
                It.IsAny<IndexingContext>()))
            .ReturnsAsync((CatalogueParentMatch?)null);
        _mocker.GetMock<ICatalogueParentLookup>()
            .Setup(x => x.FindUnclaimedByYouTubeChannelTitle(foreignTitle))
            .ReturnsAsync(CatalogueParentMatch.For(new NewsOrganisation(foreignTitle)));
        var owner = new EpisodeUrlOwner(
            null,
            new EpisodeUrlOwnerIds(YouTubeChannelId: _channelId, YouTubeChannelTitle: foreignTitle));
        var sut = _mocker.CreateInstance<EpisodeUrlRouter>();

        // Act
        var parent = await sut.FindOwningParent(_url, owner, new IndexingContext());

        // Assert
        parent.Should().BeNull();
        _mocker.GetMock<ICatalogueParentLookup>()
            .Verify(x => x.FindUnclaimedByYouTubeChannelTitle(It.IsAny<string>()), Times.Never);
    }

    [Fact(DisplayName =
        "FindOwningParent (#1609): when the desk holds the channel as additionalYouTubeChannels, FindByOwner wins " +
        "and FindOwningParent never calls FindUnclaimedByYouTubeChannelTitle — even if a foreign unclaimed org " +
        "shares the channel title.")]
    public async Task find_owning_parent_uses_additional_channel_claim_not_title()
    {
        // Arrange
        var desk = ChannelIsAdditionalChannelOf(_fixture.CreateYouTubePlaylistId());
        var foreignNamesake = new NewsOrganisation(_channelTitle);
        _mocker.GetMock<ICatalogueParentLookup>()
            .Setup(x => x.FindUnclaimedByYouTubeChannelTitle(_channelTitle))
            .ReturnsAsync(CatalogueParentMatch.For(foreignNamesake));
        var owner = new EpisodeUrlOwner(
            null,
            new EpisodeUrlOwnerIds(YouTubeChannelId: _channelId, YouTubeChannelTitle: _channelTitle));
        var sut = _mocker.CreateInstance<EpisodeUrlRouter>();

        // Act
        var parent = await sut.FindOwningParent(_url, owner, new IndexingContext());

        // Assert
        parent!.Parent.Id.Should().Be(desk.Id);
        parent.Parent.Id.Should().NotBe(foreignNamesake.Id);
        _mocker.GetMock<ICatalogueParentLookup>()
            .Verify(x => x.FindUnclaimedByYouTubeChannelTitle(It.IsAny<string>()), Times.Never);
    }

    [Fact(DisplayName =
        "PreferParent (#1609): when a playlist-scoped podcast misses and FindByOwner misses, PreferParent keeps " +
        "the podcast and never calls FindUnclaimedByYouTubeChannelTitle — a foreign title namesake must not steal " +
        "the URL.")]
    public async Task prefer_parent_never_files_via_channel_title_on_playlist_miss()
    {
        // Arrange
        var playlist = _fixture.CreateYouTubePlaylistId();
        var show = await AddPodcast(playlist);
        InPlaylist(playlist, false);
        _mocker.GetMock<ICatalogueParentLookup>()
            .Setup(x => x.FindByOwner(
                It.Is<EpisodeUrlOwnerIds>(ids => ids.YouTubeChannelId == _channelId),
                It.IsAny<Uri>(),
                It.IsAny<IndexingContext>()))
            .ReturnsAsync((CatalogueParentMatch?)null);
        _mocker.GetMock<ICatalogueParentLookup>()
            .Setup(x => x.FindUnclaimedByYouTubeChannelTitle(_channelTitle))
            .ReturnsAsync(CatalogueParentMatch.For(new NewsOrganisation(_channelTitle)));
        _mocker.Use<IPodcastService>(_mocker.CreateInstance<PodcastService>());
        var sut = _mocker.CreateInstance<EpisodeUrlRouter>();
        var ids = new EpisodeUrlOwnerIds(YouTubeChannelId: _channelId, YouTubeChannelTitle: _channelTitle);

        // Act
        var (podcast, parent) =
            await sut.PreferParentOverPlaylistScopedPodcast(show, ids, _url, new IndexingContext());

        // Assert
        podcast!.Id.Should().Be(show.Id);
        parent.Should().BeNull();
        _mocker.GetMock<ICatalogueParentLookup>()
            .Verify(x => x.FindUnclaimedByYouTubeChannelTitle(It.IsAny<string>()), Times.Never);
    }

    [Fact(DisplayName =
        "Shared channel (show playlist plus a channel-wide news organisation that already claims the channel id): a video that is not in the only playlist-scoped podcast's playlist goes to the news organisation.")]
    public async Task single_playlist_podcast_miss_goes_to_channel_wide_parent()
    {
        // Arrange
        var playlist = _fixture.CreateYouTubePlaylistId();
        var show = await AddPodcast(playlist);
        InPlaylist(playlist, false);
        var outlet = ChannelClaimedBy(null);
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var result = await sut.GetEpisodeUrlOwner(_url, new IndexingContext());

        // Assert
        result.Podcast.Should().BeNull();
        result.Parent!.Kind.Should().Be(CatalogueParentKind.NewsOrganisation);
        result.Parent.Parent.Id.Should().Be(outlet.Id);
        result.Parent.Parent.Id.Should().NotBe(show.Id);
        VerifyContains(playlist, Times.Once());
    }

    [Fact(DisplayName =
        "A playlist-scoped news organisation whose playlist does not contain the video does not take it from a channel-wide podcast on the same channel.")]
    public async Task playlist_parent_miss_keeps_channel_wide_podcast()
    {
        // Arrange
        var channelWide = await AddPodcast(string.Empty);
        var parentPlaylist = _fixture.CreateYouTubePlaylistId();
        ChannelClaimedBy(parentPlaylist);
        InPlaylist(parentPlaylist, false);
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var result = await sut.GetEpisodeUrlOwner(_url, new IndexingContext());

        // Assert
        result.Podcast!.Id.Should().Be(channelWide.Id);
    }

    [Fact(DisplayName =
        "Several playlist podcasts on a channel none of which contain the video, with no parent claiming it, " +
        "is a structured AmbiguousPodcastNameException with those podcast ids so the curator can pick (#1635 Option A).")]
    public async Task all_playlist_podcasts_miss_without_parent_is_ambiguous()
    {
        // Arrange
        var playlistA = _fixture.CreateYouTubePlaylistId();
        var playlistB = _fixture.CreateYouTubePlaylistId();
        var first = await AddPodcast(playlistA);
        var second = await AddPodcast(playlistB);
        InPlaylist(playlistA, false);
        InPlaylist(playlistB, false);
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var act = () => sut.GetEpisodeUrlOwner(_url, new IndexingContext());

        // Assert
        var ex = await act.Should().ThrowAsync<AmbiguousPodcastNameException>();
        ex.Which.PodcastIds.Should().BeEquivalentTo([first.Id, second.Id]);
        ex.Which.PodcastName.Should().Be($"youtube-channel:{_channelId}");
    }

    [Fact(DisplayName =
        "A playlist membership lookup that fails (null) fails closed instead of guessing an owner.")]
    public async Task unknown_membership_fails_closed()
    {
        // Arrange
        await AddPodcast(string.Empty);
        var playlist = _fixture.CreateYouTubePlaylistId();
        await AddPodcast(playlist);
        InPlaylist(playlist, null);
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var act = () => sut.GetEpisodeUrlOwner(_url, new IndexingContext());

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Could not check*");
    }

    [Fact(DisplayName =
        "A removed podcast on the channel never competes with a live one, so two channel-wide podcasts where one is removed is not 'multiple podcasts'.")]
    public async Task removed_podcast_is_excluded_from_channel_match()
    {
        // Arrange
        await AddPodcast(string.Empty, removed: true);
        var live = await AddPodcast(string.Empty);
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var result = await sut.GetEpisodeUrlOwner(_url, new IndexingContext());

        // Assert
        result.Podcast!.Id.Should().Be(live.Id);
    }

    [Fact(DisplayName =
        "A removed podcast whose playlist contains the video does not win over the live channel-wide podcast.")]
    public async Task removed_playlist_podcast_does_not_win()
    {
        // Arrange
        var playlist = _fixture.CreateYouTubePlaylistId();
        await AddPodcast(playlist, removed: true);
        InPlaylist(playlist, true);
        var live = await AddPodcast(string.Empty);
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var result = await sut.GetEpisodeUrlOwner(_url, new IndexingContext());

        // Assert
        result.Podcast!.Id.Should().Be(live.Id);
    }

    [Fact(DisplayName =
        "A channel whose only podcast is removed still returns it, so the submit is refused as removed instead of re-creating the podcast.")]
    public async Task removed_only_podcast_is_still_returned()
    {
        // Arrange
        var removed = await AddPodcast(string.Empty, removed: true);
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var result = await sut.GetEpisodeUrlOwner(_url, new IndexingContext());

        // Assert
        result.Podcast!.Id.Should().Be(removed.Id);
        result.Podcast.IsRemoved().Should().BeTrue();
    }

    [Fact(DisplayName =
        "End to end through the router: a channel-wide podcast on a news organisation's channel (the Electoral Dysfunction on Sky News shape) no longer takes the video; the news organisation does.")]
    public async Task router_routes_shared_channel_video_to_parent()
    {
        // Arrange
        await AddPodcast(string.Empty);
        ChannelClaimedBy(null);
        var podcastService = _mocker.CreateInstance<PodcastService>();
        _mocker.Use<IPodcastService>(podcastService);
        var router = _mocker.CreateInstance<EpisodeUrlRouter>();

        // Act
        var route = await router.RouteByOwner(_url, new IndexingContext());

        // Assert
        route.Podcast.Should().BeNull();
        route.Parent!.Kind.Should().Be(CatalogueParentKind.NewsOrganisation);
    }

    [Fact(DisplayName =
        "The Global Story shape: a stored playlist id with a stray '@' on the BBC News channel is skipped with no API call, so the channel-wide BBC News podcast still owns videos outside the other playlists.")]
    public async Task malformed_playlist_does_not_block_shared_channel()
    {
        // Arrange
        UseChannel("UC16niRr50-MSBwiO3YDb3RA");
        const string malformed = "@PLS3XGZxi7cBXo0K8Ts08kgyNwYll5n89O";
        var bbcNews = await AddPodcast(string.Empty, name: "BBC News");
        var globalNews = _fixture.CreateYouTubePlaylistId();
        var newscast = _fixture.CreateYouTubePlaylistId();
        await AddPodcast(globalNews, name: "Global News Podcast");
        await AddPodcast(newscast, name: "Newscast");
        await AddPodcast(malformed, name: "The Global Story");
        InPlaylist(globalNews, false);
        InPlaylist(newscast, false);
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var result = await sut.GetEpisodeUrlOwner(_url, new IndexingContext());

        // Assert
        result.Podcast!.Id.Should().Be(bbcNews.Id);
        // Shared helper short-circuits malformed ids (no playlistItems call); covered in YouTubePlaylistMembershipUrlRules.
        VerifyContains(malformed, Times.Once());
    }

    [Fact(DisplayName =
        "A deleted playlist (YouTube 404, read as not containing the video) on one podcast does not block its shared channel: the channel-wide podcast owns the video.")]
    public async Task deleted_playlist_does_not_block_shared_channel()
    {
        // Arrange
        var channelWide = await AddPodcast(string.Empty);
        var deleted = _fixture.CreateYouTubePlaylistId();
        await AddPodcast(deleted);
        InPlaylist(deleted, false);
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var result = await sut.GetEpisodeUrlOwner(_url, new IndexingContext());

        // Assert
        result.Podcast!.Id.Should().Be(channelWide.Id);
    }

    [Fact(DisplayName =
        "Not shared: a channel's only podcast (channel-wide) with no parent owns the video with no membership call.")]
    public async Task single_channel_wide_podcast_needs_no_membership_call()
    {
        // Arrange
        var only = await AddPodcast(string.Empty);
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var result = await sut.GetEpisodeUrlOwner(_url, new IndexingContext());

        // Assert
        result.Podcast!.Id.Should().Be(only.Id);
        _mocker.GetMock<IYouTubePlaylistMembership>().Verify(
            x => x.IsVideoInPlaylist(
                It.IsAny<IYouTubeServiceWrapper>(), It.IsAny<string>(), It.IsAny<Uri>(), It.IsAny<bool>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "Decision (#1184): when several parents claim the channel with no tie-break, a lone channel-wide podcast still keeps the URL (main-compatible), instead of AmbiguousParentNameException failing closed.")]
    public async Task ambiguous_parents_with_lone_channel_wide_podcast_keeps_podcast()
    {
        // Arrange
        var only = await AddPodcast(string.Empty);
        _mocker.GetMock<ICatalogueParentLookup>()
            .Setup(x => x.FindByOwner(
                It.IsAny<EpisodeUrlOwnerIds>(),
                It.IsAny<Uri>(),
                It.IsAny<IndexingContext>()))
            .ThrowsAsync(new AmbiguousParentNameException(
                "CatalogueParent", _channelId, [_fixture.CreateGuid(), _fixture.CreateGuid()]));
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var result = await sut.GetEpisodeUrlOwner(_url, new IndexingContext());

        // Assert
        result.Podcast!.Id.Should().Be(only.Id);
        result.Parent.Should().BeNull();
    }

    [Fact(DisplayName =
        "Decision (#1184): when several parents claim the channel with no tie-break and there is exactly one channel-wide podcast among playlist siblings that miss, that channel-wide podcast keeps the URL.")]
    public async Task ambiguous_parents_with_single_channel_wide_among_misses_keeps_podcast()
    {
        // Arrange
        var channelWide = await AddPodcast(string.Empty);
        var playlist = _fixture.CreateYouTubePlaylistId();
        await AddPodcast(playlist);
        InPlaylist(playlist, false);
        _mocker.GetMock<ICatalogueParentLookup>()
            .Setup(x => x.FindByOwner(
                It.IsAny<EpisodeUrlOwnerIds>(),
                It.IsAny<Uri>(),
                It.IsAny<IndexingContext>()))
            .ThrowsAsync(new AmbiguousParentNameException(
                "CatalogueParent", _channelId, [_fixture.CreateGuid(), _fixture.CreateGuid()]));
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var result = await sut.GetEpisodeUrlOwner(_url, new IndexingContext());

        // Assert
        result.Podcast!.Id.Should().Be(channelWide.Id);
        result.Parent.Should().BeNull();
    }

    [Fact(DisplayName =
        "Decision (#1184): when several parents claim the channel with no tie-break and no channel-wide podcast remains after playlist misses, AmbiguousParentNameException fails closed.")]
    public async Task ambiguous_parents_without_channel_wide_podcast_fails_closed()
    {
        // Arrange
        var playlistA = _fixture.CreateYouTubePlaylistId();
        var playlistB = _fixture.CreateYouTubePlaylistId();
        await AddPodcast(playlistA);
        await AddPodcast(playlistB);
        InPlaylist(playlistA, false);
        InPlaylist(playlistB, false);
        var parentIds = new[] { _fixture.CreateGuid(), _fixture.CreateGuid() };
        _mocker.GetMock<ICatalogueParentLookup>()
            .Setup(x => x.FindByOwner(
                It.IsAny<EpisodeUrlOwnerIds>(),
                It.IsAny<Uri>(),
                It.IsAny<IndexingContext>()))
            .ThrowsAsync(new AmbiguousParentNameException("CatalogueParent", _channelId, parentIds));
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var act = () => sut.GetEpisodeUrlOwner(_url, new IndexingContext());

        // Assert
        var ex = await act.Should().ThrowAsync<AmbiguousParentNameException>();
        ex.Which.ParentIds.Should().BeEquivalentTo(parentIds);
    }

    [Fact(DisplayName =
        "Not shared: a channel's only podcast (playlist-scoped) with no parent keeps the video with no membership call, because the answer could not change the owner.")]
    public async Task single_playlist_podcast_needs_no_membership_call()
    {
        // Arrange
        var playlist = _fixture.CreateYouTubePlaylistId();
        var only = await AddPodcast(playlist);
        InPlaylist(playlist, false);
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var result = await sut.GetEpisodeUrlOwner(_url, new IndexingContext());

        // Assert
        result.Podcast!.Id.Should().Be(only.Id);
        VerifyContains(playlist, Times.Never());
    }

    [Fact(DisplayName =
        "Through the router, a playlist podcast that contains the video is decided once: one membership call and at most one parent lookup, with no second check by the router.")]
    public async Task router_does_not_recheck_membership()
    {
        // Arrange
        var playlist = _fixture.CreateYouTubePlaylistId();
        var owner = await AddPodcast(playlist);
        InPlaylist(playlist, true);
        ChannelClaimedBy(null);
        _mocker.Use<IPodcastService>(_mocker.CreateInstance<PodcastService>());
        var router = _mocker.CreateInstance<EpisodeUrlRouter>();

        // Act
        var route = await router.RouteByOwner(_url, new IndexingContext());

        // Assert
        route.Podcast!.Id.Should().Be(owner.Id);
        route.Parent.Should().BeNull();
        VerifyContains(playlist, Times.Once());
        _mocker.GetMock<ICatalogueParentLookup>().Verify(
            x => x.FindByOwner(It.IsAny<EpisodeUrlOwnerIds>(), It.IsAny<Uri>(), It.IsAny<IndexingContext>()),
            Times.AtMostOnce);
    }

    [Fact(DisplayName =
        "Through the router, one playlist podcast plus a playlist-scoped news organisation, neither containing the video: the podcast keeps it (legacy rule) and the parent, whose playlist does not contain it, never takes it.")]
    public async Task router_does_not_send_video_to_non_claiming_parent()
    {
        // Arrange
        var playlist = _fixture.CreateYouTubePlaylistId();
        var podcast = await AddPodcast(playlist);
        var parentPlaylist = _fixture.CreateYouTubePlaylistId();
        InPlaylist(playlist, false);
        InPlaylist(parentPlaylist, false);
        ChannelClaimedBy(parentPlaylist);
        _mocker.Use<IPodcastService>(_mocker.CreateInstance<PodcastService>());
        var router = _mocker.CreateInstance<EpisodeUrlRouter>();

        // Act
        var route = await router.RouteByOwner(_url, new IndexingContext());

        // Assert
        route.Podcast!.Id.Should().Be(podcast.Id);
        route.Parent.Should().BeNull();
        VerifyContains(playlist, Times.Once());
        VerifyContains(parentPlaylist, Times.Once());
    }

    private NewsOrganisation ChannelIsAdditionalChannelOf(string mainPlaylistId, string? additionalPlaylistId = null)
    {
        var organisation = new NewsOrganisation(_fixture.CreateTitle())
        {
            Indexing = new CatalogueIndexingSource
            {
                YouTubeChannelId = _fixture.CreateYouTubeChannelId(),
                YouTubePlaylistId = mainPlaylistId
            },
            AdditionalYouTubeChannels = [AdditionalYouTubeChannel.ForPlaylist(_channelId, additionalPlaylistId)]
        };
        _mocker.GetMock<ICatalogueParentLookup>()
            .Setup(x => x.FindByOwner(
                It.Is<EpisodeUrlOwnerIds>(ids => ids.YouTubeChannelId == _channelId),
                It.IsAny<Uri>(),
                It.IsAny<IndexingContext>()))
            .ReturnsAsync(CatalogueParentMatch.For(organisation));
        return organisation;
    }

    [Fact(DisplayName =
        "A video on a news organisation's additional YouTube channel that is not in the playlist of the playlist-scoped podcast on that channel goes to the organisation, because the organisation claims the additional channel channel-wide and its main channel's playlist does not scope it (#1370).")]
    public async Task additional_channel_video_outside_podcast_playlist_goes_to_organisation()
    {
        // Arrange
        var podcastPlaylist = _fixture.CreateYouTubePlaylistId();
        var mainPlaylist = _fixture.CreateYouTubePlaylistId();
        await AddPodcast(podcastPlaylist);
        InPlaylist(podcastPlaylist, false);
        InPlaylist(mainPlaylist, false);
        ChannelIsAdditionalChannelOf(mainPlaylist);
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var result = await sut.GetEpisodeUrlOwner(_url, new IndexingContext());

        // Assert
        result.Podcast.Should().BeNull();
        result.Ids.YouTubeChannelId.Should().Be(_channelId);
        VerifyContains(mainPlaylist, Times.Never());
    }

    [Fact(DisplayName =
        "Through the router, a video on a news organisation's additional channel outside the playlist of the podcast on that channel is routed to the organisation, not the podcast, even when the organisation's main channel is playlist-scoped (#1370).")]
    public async Task router_routes_additional_channel_video_to_organisation()
    {
        // Arrange
        var podcastPlaylist = _fixture.CreateYouTubePlaylistId();
        var mainPlaylist = _fixture.CreateYouTubePlaylistId();
        var otherPodcastPlaylist = _fixture.CreateYouTubePlaylistId();
        await AddPodcast(podcastPlaylist);
        await AddPodcast(otherPodcastPlaylist);
        InPlaylist(podcastPlaylist, false);
        InPlaylist(otherPodcastPlaylist, false);
        InPlaylist(mainPlaylist, null);
        ChannelIsAdditionalChannelOf(mainPlaylist);
        _mocker.Use<IPodcastService>(_mocker.CreateInstance<PodcastService>());
        var router = _mocker.CreateInstance<EpisodeUrlRouter>();

        // Act
        var route = await router.RouteByOwner(_url, new IndexingContext());

        // Assert
        route.Podcast.Should().BeNull();
        route.Parent!.Kind.Should().Be(CatalogueParentKind.NewsOrganisation);
        VerifyContains(mainPlaylist, Times.Never());
    }

    [Fact(DisplayName =
        "A video on a news organisation's additional channel that is in a playlist-scoped podcast's playlist stays with the podcast, even when the organisation also scopes that channel to a playlist holding the video, because a podcast whose playlist contains the video owns it (#1370).")]
    public async Task podcast_playlist_member_beats_organisation_additional_playlist()
    {
        // Arrange
        var podcastPlaylist = _fixture.CreateYouTubePlaylistId();
        var additionalPlaylist = _fixture.CreateYouTubePlaylistId();
        var podcast = await AddPodcast(podcastPlaylist);
        InPlaylist(podcastPlaylist, true);
        InPlaylist(additionalPlaylist, true);
        ChannelIsAdditionalChannelOf(_fixture.CreateYouTubePlaylistId(), additionalPlaylist);
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var result = await sut.GetEpisodeUrlOwner(_url, new IndexingContext());

        // Assert
        result.Podcast!.Id.Should().Be(podcast.Id);
        result.Parent.Should().BeNull();
    }

    [Fact(DisplayName =
        "A video on a news organisation's additional channel that is not in the playlist-scoped podcast's playlist but is in the organisation's own playlist on that channel goes to the organisation, checking that channel's playlist and never the main channel's (#1370).")]
    public async Task organisation_additional_playlist_member_goes_to_organisation()
    {
        // Arrange
        var podcastPlaylist = _fixture.CreateYouTubePlaylistId();
        var mainPlaylist = _fixture.CreateYouTubePlaylistId();
        var additionalPlaylist = _fixture.CreateYouTubePlaylistId();
        await AddPodcast(podcastPlaylist);
        InPlaylist(podcastPlaylist, false);
        InPlaylist(mainPlaylist, false);
        InPlaylist(additionalPlaylist, true);
        var organisation = ChannelIsAdditionalChannelOf(mainPlaylist, additionalPlaylist);
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var result = await sut.GetEpisodeUrlOwner(_url, new IndexingContext());

        // Assert
        result.Podcast.Should().BeNull();
        result.Parent!.Parent.Id.Should().Be(organisation.Id);
        result.ChannelRouteDecided.Should().BeTrue();
        VerifyContains(additionalPlaylist, Times.Once());
        VerifyContains(mainPlaylist, Times.Never());
    }

    [Fact(DisplayName =
        "A video on a news organisation's additional channel that is in neither the playlist-scoped podcast's playlist nor the organisation's playlist on that channel stays with the only podcast (legacy rule), because a playlist-scoped organisation never takes a video outside its playlist (#1370).")]
    public async Task video_outside_both_playlists_stays_with_lone_playlist_podcast()
    {
        // Arrange
        var podcastPlaylist = _fixture.CreateYouTubePlaylistId();
        var additionalPlaylist = _fixture.CreateYouTubePlaylistId();
        var podcast = await AddPodcast(podcastPlaylist);
        InPlaylist(podcastPlaylist, false);
        InPlaylist(additionalPlaylist, false);
        ChannelIsAdditionalChannelOf(_fixture.CreateYouTubePlaylistId(), additionalPlaylist);
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var result = await sut.GetEpisodeUrlOwner(_url, new IndexingContext());

        // Assert
        result.Podcast!.Id.Should().Be(podcast.Id);
        result.Parent.Should().BeNull();
        VerifyContains(additionalPlaylist, Times.Once());
    }

    [Theory(DisplayName =
        "With a channel-wide podcast on a news organisation's additional channel, the organisation takes a video only when its own playlist on that channel holds it (or it claims the channel whole); otherwise the channel-wide podcast keeps it (#1370).")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, null)]
    public async Task channel_wide_podcast_versus_organisation_on_additional_channel(
        bool organisationScopedToPlaylist,
        bool? videoInOrganisationPlaylist)
    {
        // Arrange
        var channelWide = await AddPodcast(string.Empty);
        var additionalPlaylist = organisationScopedToPlaylist ? _fixture.CreateYouTubePlaylistId() : null;
        if (additionalPlaylist != null)
        {
            InPlaylist(additionalPlaylist, videoInOrganisationPlaylist);
        }

        var otherPodcastPlaylist = _fixture.CreateYouTubePlaylistId();
        await AddPodcast(otherPodcastPlaylist);
        InPlaylist(otherPodcastPlaylist, false);
        var organisation = ChannelIsAdditionalChannelOf(_fixture.CreateYouTubePlaylistId(), additionalPlaylist);
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var result = await sut.GetEpisodeUrlOwner(_url, new IndexingContext());

        // Assert
        var organisationWins = !organisationScopedToPlaylist || videoInOrganisationPlaylist == true;
        if (organisationWins)
        {
            result.Podcast.Should().BeNull();
            result.Parent!.Parent.Id.Should().Be(organisation.Id);
        }
        else
        {
            result.Podcast!.Id.Should().Be(channelWide.Id);
            result.Parent.Should().BeNull();
        }
    }

    [Fact(DisplayName =
        "When the organisation's playlist on its additional channel cannot be checked (quota, outage), URL submission fails closed rather than guessing, as for the main channel's playlist (#1370).")]
    public async Task unknown_additional_playlist_membership_fails_closed()
    {
        // Arrange
        var podcastPlaylist = _fixture.CreateYouTubePlaylistId();
        var additionalPlaylist = _fixture.CreateYouTubePlaylistId();
        var secondPlaylist = _fixture.CreateYouTubePlaylistId();
        await AddPodcast(podcastPlaylist);
        await AddPodcast(secondPlaylist);
        InPlaylist(podcastPlaylist, false);
        InPlaylist(secondPlaylist, false);
        InPlaylist(additionalPlaylist, null);
        ChannelIsAdditionalChannelOf(_fixture.CreateYouTubePlaylistId(), additionalPlaylist);
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var act = () => sut.GetEpisodeUrlOwner(_url, new IndexingContext());

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Could not check*");
    }

    [Fact(DisplayName =
        "A video on a news organisation's main channel is still scoped by the main channel's playlist when the organisation also scopes an additional channel to a different playlist, because each channel's playlist scopes only that channel (#1370).")]
    public async Task main_channel_playlist_still_scopes_main_channel()
    {
        // Arrange
        var podcastPlaylist = _fixture.CreateYouTubePlaylistId();
        var mainPlaylist = _fixture.CreateYouTubePlaylistId();
        var additionalPlaylist = _fixture.CreateYouTubePlaylistId();
        var secondPlaylist = _fixture.CreateYouTubePlaylistId();
        await AddPodcast(podcastPlaylist);
        await AddPodcast(secondPlaylist);
        InPlaylist(podcastPlaylist, false);
        InPlaylist(secondPlaylist, false);
        InPlaylist(mainPlaylist, true);
        InPlaylist(additionalPlaylist, false);
        var organisation = new NewsOrganisation(_fixture.CreateTitle())
        {
            Indexing = new CatalogueIndexingSource
            {
                YouTubeChannelId = _channelId,
                YouTubePlaylistId = mainPlaylist
            },
            AdditionalYouTubeChannels =
            [
                AdditionalYouTubeChannel.ForPlaylist(_fixture.CreateYouTubeChannelId(), additionalPlaylist)
            ]
        };
        _mocker.GetMock<ICatalogueParentLookup>()
            .Setup(x => x.FindByOwner(
                It.Is<EpisodeUrlOwnerIds>(ids => ids.YouTubeChannelId == _channelId),
                It.IsAny<Uri>(),
                It.IsAny<IndexingContext>()))
            .ReturnsAsync(CatalogueParentMatch.For(organisation));
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var result = await sut.GetEpisodeUrlOwner(_url, new IndexingContext());

        // Assert
        result.Parent!.Parent.Id.Should().Be(organisation.Id);
        VerifyContains(mainPlaylist, Times.Once());
        VerifyContains(additionalPlaylist, Times.Never());
    }

    [Theory(DisplayName =
        "End to end through the real CatalogueParentLookup and PodcastService: a video on a news organisation's playlist-scoped additional channel goes to the organisation only when that channel's playlist holds it, and otherwise stays with the podcast on that channel, because the stored additionalYouTubeChannels entry drives both the owner query and the playlist check (#1370).")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task real_lookup_and_podcast_service_route_by_additional_channel_playlist(bool inOrganisationPlaylist)
    {
        // Arrange
        var podcastPlaylist = _fixture.CreateYouTubePlaylistId();
        var mainPlaylist = _fixture.CreateYouTubePlaylistId();
        var additionalPlaylist = _fixture.CreateYouTubePlaylistId();
        var podcast = await AddPodcast(podcastPlaylist);
        InPlaylist(podcastPlaylist, false);
        InPlaylist(mainPlaylist, true);
        InPlaylist(additionalPlaylist, inOrganisationPlaylist);
        var organisation = new NewsOrganisation(_fixture.CreateTitle())
        {
            Indexing = new CatalogueIndexingSource
            {
                YouTubeChannelId = _fixture.CreateYouTubeChannelId(),
                YouTubePlaylistId = mainPlaylist
            },
            AdditionalYouTubeChannels = [AdditionalYouTubeChannel.ForPlaylist(_channelId, additionalPlaylist)]
        };
        NewsOrganisation[] organisations = [organisation];
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<System.Linq.Expressions.Expression<Func<NewsOrganisation, bool>>>()))
            .Returns((System.Linq.Expressions.Expression<Func<NewsOrganisation, bool>> p) =>
                ToAsync(organisations.Where(p.Compile())));
        _mocker.GetMock<ITvShowRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<System.Linq.Expressions.Expression<Func<RedditPodcastPoster.Models.TvShows.TvShow, bool>>>()))
            .Returns(ToAsync(Array.Empty<RedditPodcastPoster.Models.TvShows.TvShow>()));
        _mocker.GetMock<INewsShowRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<System.Linq.Expressions.Expression<Func<NewsShow, bool>>>()))
            .Returns(ToAsync(Array.Empty<NewsShow>()));
        _mocker.Use<ICatalogueParentLookup>(_mocker.CreateInstance<CatalogueParentLookup>());
        var sut = _mocker.CreateInstance<PodcastService>();

        // Act
        var result = await sut.GetEpisodeUrlOwner(_url, new IndexingContext());

        // Assert
        if (inOrganisationPlaylist)
        {
            result.Podcast.Should().BeNull();
            result.Parent!.Parent.Id.Should().Be(organisation.Id);
        }
        else
        {
            result.Podcast!.Id.Should().Be(podcast.Id);
            result.Parent.Should().BeNull();
        }

        VerifyContains(mainPlaylist, Times.Never());
    }

    private static async IAsyncEnumerable<T> ToAsync<T>(IEnumerable<T> items)
    {
        foreach (var item in items.ToList())
        {
            yield return item;
            await Task.Yield();
        }
    }
}
