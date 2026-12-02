using System.Linq.Expressions;
using Api.Dtos.Extensions;
using Api.Models;
using Api.Services.News;
using Api.Services.Podcasts;
using Api.Services.YouTube;
using Azure.Search.Documents;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.YouTube.Playlist;
using Xunit;
using Podcast = RedditPodcastPoster.Models.Podcasts.Podcast;

namespace FunctionHost.Tests.Api.Services.Podcasts;

/// <summary>
/// #1615: a podcast can hold more than one YouTube channel (<c>additionalYouTubeChannels</c> beside
/// <c>youTubeChannelId</c>), same shape and PATCH rules as news (#1370).
/// </summary>
public class PodcastAdditionalYouTubeChannelsRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<Podcast> _podcasts = [];
    private readonly List<NewsOrganisation> _organisations = [];
    private readonly List<TvShow> _shows = [];
    private readonly List<NewsShow> _newsShows = [];
    private Podcast? _savedPodcast;

    public PodcastAdditionalYouTubeChannelsRules()
    {
        _mocker.Use(System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(SearchClient)) as SearchClient);
        _mocker.Use(NullLogger<PodcastUpdateService>.Instance);
        _mocker.GetMock<IYouTubePlaylistGuard>()
            .Setup(g => g.Check(It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((YouTubePlaylistValidation?)null);
        _mocker.GetMock<IYouTubePlaylistGuard>()
            .Setup(g => g.CheckChannelAgainstPlaylist(
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((YouTubePlaylistValidation?)null);
        _mocker.GetMock<IYouTubePlaylistGuard>()
            .Setup(g => g.CheckChannelOwnsPlaylist(It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((YouTubePlaylistValidation?)null);

        _mocker.GetMock<IPodcastRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<Podcast, bool>>>()))
            .Returns((Expression<Func<Podcast, bool>> match) =>
                _podcasts.Where(match.Compile()).ToAsyncEnumerable());
        _mocker.GetMock<IPodcastRepository>()
            .Setup(r => r.GetBy(It.IsAny<Expression<Func<Podcast, bool>>>()))
            .ReturnsAsync((Expression<Func<Podcast, bool>> match) =>
                _podcasts.FirstOrDefault(match.Compile()));
        _mocker.GetMock<IPodcastRepository>()
            .Setup(r => r.Save(It.IsAny<Podcast>()))
            .Callback<Podcast>(p => _savedPodcast = p)
            .Returns(Task.CompletedTask);

        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<NewsOrganisation, bool>>>()))
            .Returns((Expression<Func<NewsOrganisation, bool>> match) =>
                _organisations.Where(match.Compile()).ToAsyncEnumerable());
        _mocker.GetMock<ITvShowRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<TvShow, bool>>>()))
            .Returns((Expression<Func<TvShow, bool>> match) =>
                _shows.Where(match.Compile()).ToAsyncEnumerable());
        _mocker.GetMock<INewsShowRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<NewsShow, bool>>>()))
            .Returns((Expression<Func<NewsShow, bool>> match) =>
                _newsShows.Where(match.Compile()).ToAsyncEnumerable());

        _mocker.Use<IChannelWideYouTubeClaimGuard>(new ChannelWideYouTubeClaimGuard(
            _mocker.GetMock<IPodcastRepository>().Object,
            _mocker.GetMock<INewsOrganisationRepository>().Object,
            _mocker.GetMock<ITvShowRepository>().Object,
            _mocker.GetMock<INewsShowRepository>().Object,
            NullLogger<ChannelWideYouTubeClaimGuard>.Instance));
    }

    private Podcast AddPodcast(Action<Podcast>? customise = null)
    {
        var podcast = _fixture.CreatePodcast(customise);
        _podcasts.Add(podcast);
        return podcast;
    }

    private Task<PodcastUpdateResult> Patch(Podcast podcast, PodcastChangeRequest change) =>
        _mocker.CreateInstance<PodcastUpdateService>()
            .UpdateAsync(new PodcastChangeRequestWrapper(podcast.Id, change), CancellationToken.None);

    [Fact(DisplayName =
        "PATCH podcast additionalYouTubeChannels stores the channels trimmed beside the main channel, and the GET returns them, because a podcast with a main and a second channel is one parent (#1615).")]
    public async Task additional_channels_are_stored_and_returned()
    {
        // Arrange
        var mainChannelId = _fixture.CreateYouTubeChannelId();
        var archiveChannelId = _fixture.CreateYouTubeChannelId();
        var clipsChannelId = _fixture.CreateYouTubeChannelId();
        var podcast = AddPodcast(p => p.YouTubeChannelId = mainChannelId);

        // Act
        var result = await Patch(podcast, new PodcastChangeRequest
        {
            AdditionalYouTubeChannels =
            [
                new AdditionalYouTubeChannelChange($" {archiveChannelId} ", null),
                new AdditionalYouTubeChannelChange(clipsChannelId, null),
                new AdditionalYouTubeChannelChange(archiveChannelId, null)
            ]
        });

        // Assert
        result.Status.Should().Be(PodcastUpdateStatus.Accepted);
        _savedPodcast.Should().BeSameAs(podcast);
        podcast.YouTubeChannelId.Should().Be(mainChannelId);
        podcast.AdditionalYouTubeChannelIdList().Should().Equal(archiveChannelId, clipsChannelId);
        podcast.ToDto().AdditionalYouTubeChannelIds.Should().Equal(archiveChannelId, clipsChannelId);
    }

    [Fact(DisplayName =
        "PATCH podcast additionalYouTubeChannels [] clears the stored channels and leaves the main channel, because a list replaces the stored list.")]
    public async Task empty_list_clears_additional_channels()
    {
        // Arrange
        var mainChannelId = _fixture.CreateYouTubeChannelId();
        var podcast = AddPodcast(p =>
        {
            p.YouTubeChannelId = mainChannelId;
            p.AdditionalYouTubeChannels = [AdditionalYouTubeChannel.ChannelWide(_fixture.CreateYouTubeChannelId())];
        });

        // Act
        var result = await Patch(podcast, new PodcastChangeRequest { AdditionalYouTubeChannels = [] });

        // Assert
        result.Status.Should().Be(PodcastUpdateStatus.Accepted);
        podcast.AdditionalYouTubeChannels.Should().BeNull();
        podcast.YouTubeChannelId.Should().Be(mainChannelId);
        podcast.ToDto().AdditionalYouTubeChannelIds.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "PATCH podcast with its own main channel as an additional channel is a BadRequest additionalYouTubeChannelIsMainChannel and nothing is saved.")]
    public async Task main_channel_cannot_be_additional()
    {
        // Arrange
        var mainChannelId = _fixture.CreateYouTubeChannelId();
        var podcast = AddPodcast(p => p.YouTubeChannelId = mainChannelId);

        // Act
        var result = await Patch(podcast, new PodcastChangeRequest
        {
            AdditionalYouTubeChannels = [new AdditionalYouTubeChannelChange(mainChannelId, null)]
        });

        // Assert
        result.Status.Should().Be(PodcastUpdateStatus.BadRequest);
        result.Code.Should().Be(AdditionalYouTubeChannels.MainChannelCode);
        _savedPodcast.Should().BeNull();
        podcast.AdditionalYouTubeChannels.Should().BeNull();
    }

    [Fact(DisplayName =
        "PATCH podcast with a channel-wide additional channel already claimed channel-wide by another podcast is a BadRequest channelWideYouTubeConflict and nothing is saved.")]
    public async Task channel_wide_additional_conflicts_with_other_podcast()
    {
        // Arrange
        var contestedChannelId = _fixture.CreateYouTubeChannelId();
        AddPodcast(p =>
        {
            p.YouTubeChannelId = contestedChannelId;
            p.YouTubePlaylistId = string.Empty;
        });
        var podcast = AddPodcast(p => p.YouTubeChannelId = _fixture.CreateYouTubeChannelId());

        // Act
        var result = await Patch(podcast, new PodcastChangeRequest
        {
            AdditionalYouTubeChannels = [new AdditionalYouTubeChannelChange(contestedChannelId, null)]
        });

        // Assert
        result.Status.Should().Be(PodcastUpdateStatus.BadRequest);
        result.Code.Should().Be(ChannelWideYouTubeClaimConflict.Code);
        _savedPodcast.Should().BeNull();
        podcast.AdditionalYouTubeChannels.Should().BeNull();
    }
}
