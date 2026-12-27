using System.Linq.Expressions;
using AutoFixture;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Discovery.Enrichers;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.YouTube.Clients;
using RedditPodcastPoster.PodcastServices.YouTube.Playlist;

namespace RedditPodcastPoster.Discovery.Tests.BusinessRules.Enrichers;

/// <summary>
/// Discovery marks results whose channel / show belongs to a news organisation or TV show (its <c>indexing</c> ids) as
/// matched, and drops the ones the indexer already picks up. All ids and names are synthetic.
/// </summary>
public class EpisodeResultsEnricherCatalogueParentRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<Podcast> _podcasts = [];
    private readonly List<NewsOrganisation> _organisations = [];
    private readonly List<TvShow> _shows = [];
    private readonly List<NewsShow> _newsShows = [];

    public EpisodeResultsEnricherCatalogueParentRules()
    {
        _mocker.GetMock<IPodcastRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<Podcast, bool>>>()))
            .Returns((Expression<Func<Podcast, bool>> p) => ToAsync(_podcasts.Where(p.Compile())));
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<NewsOrganisation, bool>>>()))
            .Returns((Expression<Func<NewsOrganisation, bool>> p) => ToAsync(_organisations.Where(p.Compile())));
        _mocker.GetMock<ITvShowRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<TvShow, bool>>>()))
            .Returns((Expression<Func<TvShow, bool>> p) => ToAsync(_shows.Where(p.Compile())));
        _mocker.GetMock<INewsShowRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<NewsShow, bool>>>()))
            .Returns((Expression<Func<NewsShow, bool>> p) => ToAsync(_newsShows.Where(p.Compile())));
        _mocker.Use<IEpisodeResultEnricher>(new EpisodeResultEnricher());
    }

    private EpisodeResult CreateEpisodeResult(Action<PodcastServiceIds> ids)
    {
        var result = new EpisodeResult(
            _fixture.Create<string>(),
            DateTime.UtcNow.AddDays(-1),
            _fixture.Create<string>(),
            _fixture.Create<string>(),
            null,
            _fixture.Create<string>(),
            _fixture.Create<string>(),
            DiscoverService.YouTube);
        ids(result.PodcastIds);
        return result;
    }

    private NewsOrganisation AddOrganisation(Action<CatalogueIndexingSource> indexing)
    {
        var organisation = new NewsOrganisation(_fixture.Create<string>()) { Indexing = new CatalogueIndexingSource() };
        indexing(organisation.Indexing);
        _organisations.Add(organisation);
        return organisation;
    }

    private TvShow AddShow(Action<CatalogueIndexingSource> indexing)
    {
        var show = new TvShow(_fixture.Create<string>()) { Indexing = new CatalogueIndexingSource() };
        indexing(show.Indexing);
        _shows.Add(show);
        return show;
    }

    private NewsShow AddNewsShow(
        NewsOrganisation organisation,
        Action<CatalogueIndexingSource>? indexing = null,
        string? additionalChannelId = null,
        bool removed = false)
    {
        var show = new NewsShow(_fixture.Create<string>())
        {
            NewsOrganisationId = organisation.Id,
            NewsOrganisationName = organisation.Name,
            Removed = removed ? true : null
        };
        if (indexing is not null)
        {
            show.Indexing = new CatalogueIndexingSource();
            indexing(show.Indexing);
        }

        if (additionalChannelId is not null)
        {
            show.AdditionalYouTubeChannels = [AdditionalYouTubeChannel.ChannelWide(additionalChannelId)];
        }

        _newsShows.Add(show);
        return show;
    }

    private async Task<List<RedditPodcastPoster.Discovery.Models.EnrichedEpisodeResult>> Enrich(EpisodeResult result)
    {
        var sut = _mocker.CreateInstance<EpisodeResultsEnricher>();
        return await sut.EnrichWithPodcastDetails([result]).ToListAsync();
    }

    [Fact(DisplayName =
        "A discovered video on a YouTube channel that a news organisation indexes all episodes of is matched to the organisation's id as indexing everything, so discovery drops it (the indexer already ingests it) instead of offering it as an unknown channel.")]
    public async Task auto_indexed_news_organisation_channel_is_matched_and_indexed()
    {
        // Arrange
        var channelId = _fixture.Create<string>();
        var organisation = AddOrganisation(i =>
        {
            i.YouTubeChannelId = channelId;
            i.IndexAllEpisodes = true;
        });
        var result = CreateEpisodeResult(ids => ids.YouTube = channelId);

        // Act
        var enriched = await Enrich(result);

        // Assert
        var match = enriched.Single().PodcastResults.Should().ContainSingle().Subject;
        match.PodcastId.Should().Be(organisation.Id);
        match.IndexAllEpisodes.Should().BeTrue();
    }

    [Fact(DisplayName =
        "A discovered episode of a Spotify show a TV show keeps but does not auto-index is matched to the show's id and not marked as indexed, so the curator sees it as a known show rather than an unknown one.")]
    public async Task tv_show_spotify_show_is_matched_but_not_indexed()
    {
        // Arrange
        var spotifyId = _fixture.Create<string>();
        var show = AddShow(i => i.SpotifyId = spotifyId);
        var result = CreateEpisodeResult(ids => ids.Spotify = spotifyId);

        // Act
        var enriched = await Enrich(result);

        // Assert
        var match = enriched.Single().PodcastResults.Should().ContainSingle().Subject;
        match.PodcastId.Should().Be(show.Id);
        match.IndexAllEpisodes.Should().BeFalse();
    }

    [Fact(DisplayName =
        "When two TV shows keep the same Apple podcast id, the auto-indexed one is the match, the same tie-break as podcasts sharing an id.")]
    public async Task shared_apple_id_prefers_auto_indexed_parent()
    {
        // Arrange
        var appleId = _fixture.Create<long>();
        AddShow(i => i.AppleId = appleId);
        var indexed = AddShow(i =>
        {
            i.AppleId = appleId;
            i.IndexAllEpisodes = true;
        });
        var result = CreateEpisodeResult(ids => ids.Apple = appleId);

        // Act
        var enriched = await Enrich(result);

        // Assert
        enriched.Single().PodcastResults.Should().ContainSingle().Which.PodcastId.Should().Be(indexed.Id);
    }

    [Fact(DisplayName =
        "A podcast and a news organisation both on the episode's channel are both matched, so neither owner is hidden from the curator.")]
    public async Task podcast_and_parent_are_both_matched()
    {
        // Arrange
        var channelId = _fixture.Create<string>();
        var podcast = new Podcast { Id = _fixture.Create<Guid>(), Name = _fixture.Create<string>(), YouTubeChannelId = channelId };
        _podcasts.Add(podcast);
        var organisation = AddOrganisation(i => i.YouTubeChannelId = channelId);
        var result = CreateEpisodeResult(ids => ids.YouTube = channelId);

        // Act
        var enriched = await Enrich(result);

        // Assert
        enriched.Single().PodcastResults.Select(x => x.PodcastId).Should()
            .BeEquivalentTo([podcast.Id, organisation.Id]);
    }

    [Fact(DisplayName =
        "A discovered episode whose channel no podcast, news organisation or TV show owns has no match.")]
    public async Task unowned_channel_has_no_match()
    {
        // Arrange
        AddOrganisation(i => i.YouTubeChannelId = _fixture.Create<string>());
        var result = CreateEpisodeResult(ids => ids.YouTube = _fixture.Create<string>());

        // Act
        var enriched = await Enrich(result);

        // Assert
        enriched.Single().PodcastResults.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "News organisations and TV shows are read once per discovery run, not once per result, because a run enriches hundreds of results and these containers are small.")]
    public async Task parents_are_loaded_once_per_run()
    {
        // Arrange
        var channelId = _fixture.Create<string>();
        var organisation = AddOrganisation(i => i.YouTubeChannelId = channelId);
        EpisodeResult[] results =
        [
            CreateEpisodeResult(ids => ids.YouTube = channelId),
            CreateEpisodeResult(ids => ids.Spotify = _fixture.Create<string>())
        ];
        var sut = _mocker.CreateInstance<EpisodeResultsEnricher>();

        // Act
        var enriched = await sut.EnrichWithPodcastDetails(results).ToListAsync();

        // Assert
        enriched[0].PodcastResults.Should().ContainSingle().Which.PodcastId.Should().Be(organisation.Id);
        enriched[1].PodcastResults.Should().BeEmpty();
        _mocker.GetMock<INewsOrganisationRepository>().Verify(
            r => r.GetAllBy(It.IsAny<Expression<Func<NewsOrganisation, bool>>>()), Times.Once);
        _mocker.GetMock<ITvShowRepository>().Verify(
            r => r.GetAllBy(It.IsAny<Expression<Func<TvShow, bool>>>()), Times.Once);
        _mocker.GetMock<INewsShowRepository>().Verify(
            r => r.GetAllBy(It.IsAny<Expression<Func<NewsShow, bool>>>()), Times.Once);
    }

    [Fact(DisplayName =
        "When a channel-wide podcast and a playlist-scoped podcast that indexes every episode share a YouTube channel, " +
        "discovery matches the channel-wide podcast and does not mark the video index-all, because a playlist does not " +
        "cover the rest of the channel.")]
    public async Task shared_channel_prefers_channel_wide_podcast_over_playlist_scoped_index_all()
    {
        // Arrange
        var channelId = _fixture.Create<string>();
        var playlistId = CreatePlaylistId();
        AddPodcast(p =>
        {
            p.YouTubeChannelId = channelId;
            p.YouTubePlaylistId = playlistId;
            p.IndexAllEpisodes = true;
        });
        var channelWide = AddPodcast(p => p.YouTubeChannelId = channelId);
        var result = CreateEpisodeResult(ids => ids.YouTube = channelId);
        AttachYouTube(result, CreateVideoId());

        // Act
        var enriched = await Enrich(result);

        // Assert
        var match = enriched.Single().PodcastResults.Should().ContainSingle().Subject;
        match.PodcastId.Should().Be(channelWide.Id);
        match.IndexAllEpisodes.Should().BeFalse();
        _mocker.GetMock<IYouTubePlaylistMembership>().Verify(m => m.Contains(
            It.IsAny<IYouTubeServiceWrapper>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact(DisplayName =
        "When a channel-wide news organisation and a playlist-scoped TV show that indexes every episode share a YouTube " +
        "channel, discovery matches the organisation and does not mark the video index-all, because the show's playlist " +
        "does not cover the outlet's other videos.")]
    public async Task shared_channel_prefers_channel_wide_parent_over_playlist_scoped_index_all()
    {
        // Arrange
        var channelId = _fixture.Create<string>();
        AddShow(i =>
        {
            i.YouTubeChannelId = channelId;
            i.YouTubePlaylistId = CreatePlaylistId();
            i.IndexAllEpisodes = true;
        });
        var channelWide = AddOrganisation(i => i.YouTubeChannelId = channelId);
        var result = CreateEpisodeResult(ids => ids.YouTube = channelId);
        AttachYouTube(result, CreateVideoId());

        // Act
        var enriched = await Enrich(result);

        // Assert
        var match = enriched.Single().PodcastResults.Should().ContainSingle().Subject;
        match.PodcastId.Should().Be(channelWide.Id);
        match.IndexAllEpisodes.Should().BeFalse();
        _mocker.GetMock<IYouTubePlaylistMembership>().Verify(m => m.Contains(
            It.IsAny<IYouTubeServiceWrapper>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact(DisplayName =
        "When a channel-wide podcast and a playlist-scoped TV show that indexes every episode share a channel, a video " +
        "outside that playlist stays matched to both and is not index-all, because the show does not cover the podcast's channel.")]
    public async Task shared_channel_podcast_and_playlist_scoped_parent_does_not_eliminate_video_outside_playlist()
    {
        // Arrange
        var channelId = _fixture.Create<string>();
        var playlistId = CreatePlaylistId();
        var videoId = CreateVideoId();
        var podcast = AddPodcast(p => p.YouTubeChannelId = channelId);
        var show = AddShow(i =>
        {
            i.YouTubeChannelId = channelId;
            i.YouTubePlaylistId = playlistId;
            i.IndexAllEpisodes = true;
        });
        var result = CreateEpisodeResult(ids => ids.YouTube = channelId);
        AttachYouTube(result, videoId);
        _mocker.GetMock<IYouTubePlaylistMembership>()
            .Setup(m => m.Contains(It.IsAny<IYouTubeServiceWrapper>(), playlistId, videoId))
            .ReturnsAsync(false);

        // Act
        var enriched = await Enrich(result);

        // Assert
        var matches = enriched.Single().PodcastResults;
        matches.Select(x => x.PodcastId).Should().BeEquivalentTo([podcast.Id, show.Id]);
        matches.Should().OnlyContain(x => !x.IndexAllEpisodes);
    }

    [Theory(DisplayName =
        "A playlist-scoped podcast that indexes every episode eliminates a discovered video only when that video is in " +
        "its playlist; otherwise the video stays matched and is not index-all, including when membership cannot be checked.")]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public async Task playlist_scoped_podcast_eliminates_only_videos_in_its_playlist(bool? inPlaylist)
    {
        // Arrange
        var channelId = _fixture.Create<string>();
        var playlistId = CreatePlaylistId();
        var videoId = CreateVideoId();
        var podcast = AddPodcast(p =>
        {
            p.YouTubeChannelId = channelId;
            p.YouTubePlaylistId = playlistId;
            p.IndexAllEpisodes = true;
        });
        var result = CreateEpisodeResult(ids => ids.YouTube = channelId);
        AttachYouTube(result, videoId);
        _mocker.GetMock<IYouTubePlaylistMembership>()
            .Setup(m => m.Contains(It.IsAny<IYouTubeServiceWrapper>(), playlistId, videoId))
            .ReturnsAsync(inPlaylist);

        // Act
        var enriched = await Enrich(result);

        // Assert
        var match = enriched.Single().PodcastResults.Should().ContainSingle().Subject;
        match.PodcastId.Should().Be(podcast.Id);
        match.IndexAllEpisodes.Should().Be(inPlaylist == true);
    }

    [Theory(DisplayName =
        "A playlist-scoped TV show that indexes every episode eliminates a discovered video only when that video is in " +
        "its playlist; otherwise the video stays matched and is not index-all, including when membership cannot be checked.")]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public async Task playlist_scoped_parent_eliminates_only_videos_in_its_playlist(bool? inPlaylist)
    {
        // Arrange
        var channelId = _fixture.Create<string>();
        var playlistId = CreatePlaylistId();
        var videoId = CreateVideoId();
        var show = AddShow(i =>
        {
            i.YouTubeChannelId = channelId;
            i.YouTubePlaylistId = playlistId;
            i.IndexAllEpisodes = true;
        });
        var result = CreateEpisodeResult(ids => ids.YouTube = channelId);
        AttachYouTube(result, videoId);
        _mocker.GetMock<IYouTubePlaylistMembership>()
            .Setup(m => m.Contains(It.IsAny<IYouTubeServiceWrapper>(), playlistId, videoId))
            .ReturnsAsync(inPlaylist);

        // Act
        var enriched = await Enrich(result);

        // Assert
        var match = enriched.Single().PodcastResults.Should().ContainSingle().Subject;
        match.PodcastId.Should().Be(show.Id);
        match.IndexAllEpisodes.Should().Be(inPlaylist == true);
    }

    [Fact(DisplayName =
        "A discovered video whose YouTube URL names the playlist-scoped podcast's playlist is index-all without a " +
        "playlist lookup, because the link already places the video in that playlist.")]
    public async Task playlist_url_marks_playlist_scoped_podcast_index_all_without_lookup()
    {
        // Arrange
        var channelId = _fixture.Create<string>();
        var playlistId = CreatePlaylistId();
        var videoId = CreateVideoId();
        var podcast = AddPodcast(p =>
        {
            p.YouTubeChannelId = channelId;
            p.YouTubePlaylistId = playlistId;
            p.IndexAllEpisodes = true;
        });
        var result = CreateEpisodeResult(ids => ids.YouTube = channelId);
        AttachYouTube(result, videoId, playlistId);

        // Act
        var enriched = await Enrich(result);

        // Assert
        var match = enriched.Single().PodcastResults.Should().ContainSingle().Subject;
        match.PodcastId.Should().Be(podcast.Id);
        match.IndexAllEpisodes.Should().BeTrue();
        _mocker.GetMock<IYouTubePlaylistMembership>().Verify(m => m.Contains(
            It.IsAny<IYouTubeServiceWrapper>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact(DisplayName =
        "A discovered video whose YouTube URL names the playlist-scoped TV show's playlist is index-all without a " +
        "playlist lookup, because the link already places the video in that playlist.")]
    public async Task playlist_url_marks_playlist_scoped_parent_index_all_without_lookup()
    {
        // Arrange
        var channelId = _fixture.Create<string>();
        var playlistId = CreatePlaylistId();
        var videoId = CreateVideoId();
        var show = AddShow(i =>
        {
            i.YouTubeChannelId = channelId;
            i.YouTubePlaylistId = playlistId;
            i.IndexAllEpisodes = true;
        });
        var result = CreateEpisodeResult(ids => ids.YouTube = channelId);
        AttachYouTube(result, videoId, playlistId);

        // Act
        var enriched = await Enrich(result);

        // Assert
        var match = enriched.Single().PodcastResults.Should().ContainSingle().Subject;
        match.PodcastId.Should().Be(show.Id);
        match.IndexAllEpisodes.Should().BeTrue();
        _mocker.GetMock<IYouTubePlaylistMembership>().Verify(m => m.Contains(
            It.IsAny<IYouTubeServiceWrapper>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Theory(DisplayName =
        "A discovered result with a blank Spotify show id or YouTube channel id matches no owner, because a blank id is " +
        "no id and must not pick a podcast (whose unset ids are \"\"), news organisation or TV show whose id is unset.")]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, "")]
    [InlineData(null, "   ")]
    public async Task blank_ids_match_no_owner(string? spotifyId, string? youTubeChannelId)
    {
        // Arrange
        _podcasts.Add(new Podcast { Id = _fixture.Create<Guid>(), Name = _fixture.Create<string>(), IndexAllEpisodes = true });
        AddOrganisation(i => i.IndexAllEpisodes = true);
        AddShow(i => i.IndexAllEpisodes = true);
        var result = CreateEpisodeResult(ids =>
        {
            ids.Spotify = spotifyId;
            ids.YouTube = youTubeChannelId;
        });

        // Act
        var enriched = await Enrich(result);

        // Assert
        enriched.Single().PodcastResults.Should().BeEmpty();
    }

    private Podcast AddPodcast(Action<Podcast> configure)
    {
        var podcast = new Podcast { Id = _fixture.Create<Guid>(), Name = _fixture.Create<string>() };
        configure(podcast);
        _podcasts.Add(podcast);
        return podcast;
    }

    private static void AttachYouTube(EpisodeResult result, string videoId, string? playlistId = null)
    {
        var url = playlistId == null
            ? $"https://www.youtube.com/watch?v={videoId}"
            : $"https://www.youtube.com/watch?v={videoId}&list={playlistId}";
        result.Urls.YouTube = new Uri(url);
    }

    private string CreateVideoId() => CreateToken(11);

    private string CreatePlaylistId() => CreateToken(32, "PL");

    private string CreateToken(int length, string prefix = "")
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
        var chars = new char[length];
        for (var i = 0; i < length; i++)
        {
            chars[i] = alphabet[(_fixture.Create<int>() & int.MaxValue) % alphabet.Length];
        }

        return prefix + new string(chars);
    }

    [Fact(DisplayName =
        "A discovered video on a podcast's additional YouTube channel is matched to that podcast and, when the podcast indexes every episode, is index-all without a playlist lookup, because the main playlist does not scope an additional channel (#1615).")]
    public async Task podcast_additional_channel_is_matched_channel_wide()
    {
        // Arrange
        var additionalChannelId = _fixture.Create<string>();
        var podcast = AddPodcast(p =>
        {
            p.YouTubeChannelId = _fixture.Create<string>();
            p.YouTubePlaylistId = CreatePlaylistId();
            p.IndexAllEpisodes = true;
            p.AdditionalYouTubeChannels = [AdditionalYouTubeChannel.ChannelWide(additionalChannelId)];
        });
        var result = CreateEpisodeResult(ids => ids.YouTube = additionalChannelId);
        AttachYouTube(result, CreateVideoId());

        // Act
        var enriched = await Enrich(result);

        // Assert
        var match = enriched.Single().PodcastResults.Should().ContainSingle().Subject;
        match.PodcastId.Should().Be(podcast.Id);
        match.IndexAllEpisodes.Should().BeTrue();
        match.YouTubePlaylistId.Should().BeEmpty();
        _mocker.GetMock<IYouTubePlaylistMembership>().Verify(m => m.Contains(
            It.IsAny<IYouTubeServiceWrapper>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact(DisplayName =
        "A discovered video on a news organisation's additional YouTube channel is matched to the organisation, and when the organisation indexes every episode it is index-all without a playlist lookup, because the main playlist does not scope an additional channel.")]
    public async Task additional_channel_is_matched_channel_wide()
    {
        // Arrange
        var additionalChannelId = _fixture.Create<string>();
        var organisation = AddOrganisation(i =>
        {
            i.YouTubeChannelId = _fixture.Create<string>();
            i.YouTubePlaylistId = CreatePlaylistId();
            i.IndexAllEpisodes = true;
        });
        organisation.AdditionalYouTubeChannels = [AdditionalYouTubeChannel.ChannelWide(additionalChannelId)];
        var result = CreateEpisodeResult(ids => ids.YouTube = additionalChannelId);
        AttachYouTube(result, CreateVideoId());

        // Act
        var enriched = await Enrich(result);

        // Assert
        var match = enriched.Single().PodcastResults.Should().ContainSingle().Subject;
        match.PodcastId.Should().Be(organisation.Id);
        match.IndexAllEpisodes.Should().BeTrue();
        _mocker.GetMock<IYouTubePlaylistMembership>().Verify(m => m.Contains(
            It.IsAny<IYouTubeServiceWrapper>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact(DisplayName =
        "When a news organisation is matched by its Spotify id and the discovered video is on one of its additional YouTube channels, the match reports no YouTube playlist, because the main channel's playlist does not scope an additional channel (#1370).")]
    public async Task spotify_matched_organisation_on_additional_channel_reports_no_main_playlist()
    {
        // Arrange
        var spotifyId = _fixture.Create<string>();
        var additionalChannelId = _fixture.Create<string>();
        var organisation = AddOrganisation(i =>
        {
            i.SpotifyId = spotifyId;
            i.YouTubeChannelId = _fixture.Create<string>();
            i.YouTubePlaylistId = CreatePlaylistId();
        });
        organisation.AdditionalYouTubeChannels = [AdditionalYouTubeChannel.ChannelWide(additionalChannelId)];
        var result = CreateEpisodeResult(ids =>
        {
            ids.Spotify = spotifyId;
            ids.YouTube = additionalChannelId;
        });
        AttachYouTube(result, CreateVideoId());

        // Act
        var enriched = await Enrich(result);

        // Assert
        var match = enriched.Single().PodcastResults.Should().ContainSingle().Subject;
        match.PodcastId.Should().Be(organisation.Id);
        match.YouTubePlaylistId.Should().BeEmpty();
    }

    [Theory(DisplayName =
        "A news organisation that indexes every episode and scopes one of its additional YouTube channels to a playlist eliminates a discovered video on that channel only when the video is in that channel's playlist (never the main playlist), and reports that playlist, including when membership cannot be checked.")]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public async Task playlist_scoped_additional_channel_eliminates_only_videos_in_its_playlist(bool? inPlaylist)
    {
        // Arrange
        var additionalChannelId = _fixture.Create<string>();
        var mainPlaylistId = CreatePlaylistId();
        var additionalPlaylistId = CreatePlaylistId();
        var videoId = CreateVideoId();
        var organisation = AddOrganisation(i =>
        {
            i.YouTubeChannelId = _fixture.Create<string>();
            i.YouTubePlaylistId = mainPlaylistId;
            i.IndexAllEpisodes = true;
        });
        organisation.AdditionalYouTubeChannels =
            [AdditionalYouTubeChannel.ForPlaylist(additionalChannelId, additionalPlaylistId)];
        var result = CreateEpisodeResult(ids => ids.YouTube = additionalChannelId);
        AttachYouTube(result, videoId);
        _mocker.GetMock<IYouTubePlaylistMembership>()
            .Setup(m => m.Contains(It.IsAny<IYouTubeServiceWrapper>(), additionalPlaylistId, videoId))
            .ReturnsAsync(inPlaylist);

        // Act
        var enriched = await Enrich(result);

        // Assert
        var match = enriched.Single().PodcastResults.Should().ContainSingle().Subject;
        match.PodcastId.Should().Be(organisation.Id);
        match.IndexAllEpisodes.Should().Be(inPlaylist == true);
        match.YouTubePlaylistId.Should().Be(additionalPlaylistId);
        _mocker.GetMock<IYouTubePlaylistMembership>().Verify(m => m.Contains(
            It.IsAny<IYouTubeServiceWrapper>(), mainPlaylistId, It.IsAny<string>()), Times.Never);
    }

    [Fact(DisplayName =
        "When a news organisation is matched by its Spotify id and the discovered video is on one of its playlist-scoped additional YouTube channels, the match reports that channel's playlist, not the main channel's (#1370).")]
    public async Task spotify_matched_organisation_on_playlist_scoped_additional_channel_reports_that_playlist()
    {
        // Arrange
        var spotifyId = _fixture.Create<string>();
        var additionalChannelId = _fixture.Create<string>();
        var additionalPlaylistId = CreatePlaylistId();
        var organisation = AddOrganisation(i =>
        {
            i.SpotifyId = spotifyId;
            i.YouTubeChannelId = _fixture.Create<string>();
            i.YouTubePlaylistId = CreatePlaylistId();
        });
        organisation.AdditionalYouTubeChannels =
            [AdditionalYouTubeChannel.ForPlaylist(additionalChannelId, additionalPlaylistId)];
        var result = CreateEpisodeResult(ids =>
        {
            ids.Spotify = spotifyId;
            ids.YouTube = additionalChannelId;
        });
        AttachYouTube(result, CreateVideoId());

        // Act
        var enriched = await Enrich(result);

        // Assert
        var match = enriched.Single().PodcastResults.Should().ContainSingle().Subject;
        match.PodcastId.Should().Be(organisation.Id);
        match.YouTubePlaylistId.Should().Be(additionalPlaylistId);
    }

    [Fact(DisplayName =
        "A discovered video on a news show's main or additional YouTube channel is matched to the show's id (with " +
        "index-all when flagged, and without scoping additional channels to the main playlist), so discovery sees " +
        "show-owned channels just like organisation-owned channels (#1644).")]
    public async Task news_show_main_and_additional_channels_are_matched()
    {
        // Arrange
        var organisation = new NewsOrganisation(_fixture.Create<string>());
        _organisations.Add(organisation);
        var mainChannelId = _fixture.Create<string>();
        var additionalChannelId = _fixture.Create<string>();
        var show = AddNewsShow(
            organisation,
            i =>
            {
                i.YouTubeChannelId = mainChannelId;
                i.YouTubePlaylistId = CreatePlaylistId();
                i.IndexAllEpisodes = true;
            },
            additionalChannelId);
        var mainResult = CreateEpisodeResult(ids => ids.YouTube = mainChannelId);
        AttachYouTube(mainResult, CreateVideoId(), show.Indexing!.YouTubePlaylistId);
        var additionalResult = CreateEpisodeResult(ids => ids.YouTube = additionalChannelId);
        AttachYouTube(additionalResult, CreateVideoId());
        var sut = _mocker.CreateInstance<EpisodeResultsEnricher>();

        // Act
        var enriched = await sut.EnrichWithPodcastDetails([mainResult, additionalResult]).ToListAsync();

        // Assert
        var mainMatch = enriched[0].PodcastResults.Should().ContainSingle().Subject;
        mainMatch.PodcastId.Should().Be(show.Id);
        mainMatch.IndexAllEpisodes.Should().BeTrue();

        var additionalMatch = enriched[1].PodcastResults.Should().ContainSingle().Subject;
        additionalMatch.PodcastId.Should().Be(show.Id);
        additionalMatch.IndexAllEpisodes.Should().BeTrue();
        additionalMatch.YouTubePlaylistId.Should().BeEmpty();
        _mocker.GetMock<IYouTubePlaylistMembership>().Verify(m => m.Contains(
            It.IsAny<IYouTubeServiceWrapper>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact(DisplayName =
        "A discovered video owned by an unremoved news show under a removed owning news organisation is marked " +
        "Removed and suppresses unrelated shows, because the owning organisation's removal suppresses its shows too (#1644).")]
    public async Task news_show_under_removed_organisation_is_marked_removed()
    {
        // Arrange
        var organisation = new NewsOrganisation(_fixture.Create<string>()) { Removed = true };
        _organisations.Add(organisation);
        var channelId = _fixture.Create<string>();
        var show = AddNewsShow(organisation, i => i.YouTubeChannelId = channelId);
        var result = CreateEpisodeResult(ids => ids.YouTube = channelId);

        // Act
        var enriched = await Enrich(result);

        // Assert
        var match = enriched.Single().PodcastResults.Should().ContainSingle().Subject;
        match.PodcastId.Should().Be(show.Id);
        match.Removed.Should().BeTrue();
        match.SuppressesUnrelatedShows.Should().BeTrue();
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
