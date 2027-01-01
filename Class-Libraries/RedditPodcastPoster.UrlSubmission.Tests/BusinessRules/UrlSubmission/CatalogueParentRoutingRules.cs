using System.Linq.Expressions;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Heroes;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.YouTube.Clients;
using RedditPodcastPoster.PodcastServices.YouTube.Playlist;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Factories;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Planning;
using RedditPodcastPoster.UrlSubmission.Processors;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.UrlSubmission.Submitters;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>
/// A URL from a channel / show owned by a news organisation or TV show (its <c>indexing</c> ids) is stored
/// under that parent, never as a new podcast. All ids and names are synthetic.
/// </summary>
public class CatalogueParentRoutingRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<NewsOrganisation> _organisations = [];
    private readonly List<NewsShow> _newsShows = [];
    private readonly List<TvShow> _shows = [];
    private readonly List<NewsReport> _reports = [];
    private readonly List<TvShowEpisode> _tvEpisodes = [];
    private readonly List<NewsReport> _savedReports = [];
    private IReadOnlyList<Podcast> _podcasts = [];

    public CatalogueParentRoutingRules()
    {
        _mocker.Use<TimeProvider>(TimeProvider.System);
        _mocker.GetMock<IPodcastRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<Podcast, bool>>>()))
            .Returns((Expression<Func<Podcast, bool>> p) => ToAsync(_podcasts.Where(p.Compile())));
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<NewsOrganisation, bool>>>()))
            .Returns((Expression<Func<NewsOrganisation, bool>> p) => ToAsync(_organisations.Where(p.Compile())));
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(r => r.GetNewsOrganisation(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) => _organisations.SingleOrDefault(x => x.Id == id));
        _mocker.GetMock<ITvShowRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<TvShow, bool>>>()))
            .Returns((Expression<Func<TvShow, bool>> p) => ToAsync(_shows.Where(p.Compile())));
        _mocker.GetMock<ITvShowRepository>()
            .Setup(r => r.GetTvShow(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) => _shows.SingleOrDefault(x => x.Id == id));
        _mocker.GetMock<INewsShowRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<NewsShow, bool>>>()))
            .Returns((Expression<Func<NewsShow, bool>> p) => ToAsync(_newsShows.Where(p.Compile())));
        _mocker.GetMock<INewsShowRepository>()
            .Setup(r => r.GetNewsShow(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) => _newsShows.SingleOrDefault(x => x.Id == id));
        _mocker.GetMock<INewsReportRepository>()
            .Setup(r => r.GetBy(It.IsAny<Expression<Func<NewsReport, bool>>>()))
            .ReturnsAsync((Expression<Func<NewsReport, bool>> p) => _reports.FirstOrDefault(p.Compile()));
        _mocker.GetMock<INewsReportRepository>()
            .Setup(r => r.Save(It.IsAny<NewsReport>()))
            .Callback<NewsReport>(report => { _reports.Remove(report); _reports.Add(report); _savedReports.Add(report); })
            .Returns(Task.CompletedTask);
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(r => r.GetBy(It.IsAny<Expression<Func<TvShowEpisode, bool>>>()))
            .ReturnsAsync((Expression<Func<TvShowEpisode, bool>> p) => _tvEpisodes.FirstOrDefault(p.Compile()));
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(r => r.Save(It.IsAny<TvShowEpisode>()))
            .Callback<TvShowEpisode>(episode => { _tvEpisodes.Remove(episode); _tvEpisodes.Add(episode); })
            .Returns(Task.CompletedTask);
        _mocker.GetMock<INewsReportRepository>()
            .Setup(r => r.GetByNewsOrganisationId(It.IsAny<Guid>()))
            .Returns((Guid id) => ToAsync(_reports.Where(x => x.NewsOrganisationId == id)));
        _mocker.GetMock<INewsReportRepository>()
            .Setup(r => r.GetByNewsOrganisationId(
                It.IsAny<Guid>(), It.IsAny<Expression<Func<NewsReport, bool>>>()))
            .Returns((Guid id, Expression<Func<NewsReport, bool>> filter) =>
                ToAsync(_reports.Where(x => x.NewsOrganisationId == id).Where(filter.Compile())));
        _mocker.GetMock<INewsReportRepository>()
            .Setup(r => r.GetNewsReportWithETag(It.IsAny<Guid>(), It.IsAny<Guid>()))
            .ReturnsAsync((Guid orgId, Guid reportId) =>
            {
                var found = _reports.FirstOrDefault(x => x.NewsOrganisationId == orgId && x.Id == reportId);
                return found is null
                    ? null
                    : new RedditPodcastPoster.Persistence.Abstractions.Repositories.ETagged<NewsReport>(found, "etag");
            });
        _mocker.GetMock<INewsReportRepository>()
            .Setup(r => r.TryReplace(It.IsAny<NewsReport>(), It.IsAny<string>()))
            .ReturnsAsync((NewsReport report, string _) =>
            {
                _reports.RemoveAll(x => x.Id == report.Id);
                _reports.Add(report);
                _savedReports.Add(report);
                return true;
            });
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(r => r.GetByTvShowId(It.IsAny<Guid>()))
            .Returns((Guid id) => ToAsync(_tvEpisodes.Where(x => x.TvShowId == id)));
        _mocker.Use<ICatalogueParentLookup>(_mocker.CreateInstance<CatalogueParentLookup>());
        _mocker.Use<IEpisodeUrlRouter>(_mocker.CreateInstance<EpisodeUrlRouter>());
        // The parent submitter's URL is categorised with nothing resolved unless a test says otherwise.
        _mocker.GetMock<IUrlCategoriser>()
            .Setup(c => c.Categorise(
                It.IsAny<Podcast>(), It.IsAny<IReadOnlyList<Episode>>(), It.IsAny<Uri>(), It.IsAny<IndexingContext>(),
                It.IsAny<bool>(), It.IsAny<NonPodcastServiceItemMetaData?>(), It.IsAny<bool>()))
            .ReturnsAsync(new CategorisedItem(null, null, null, null, null, null, null, Service.Other));
    }

    private Uri YouTubeUrl() => new($"https://www.youtube.com/watch?v={_fixture.CreateYouTubeId()}");

    private void OwnerIs(Uri url, Podcast? podcast, EpisodeUrlOwnerIds ids) =>
        _mocker.GetMock<IPodcastService>()
            .Setup(s => s.GetEpisodeUrlOwner(url, It.IsAny<IndexingContext>()))
            .ReturnsAsync(new EpisodeUrlOwner(podcast, ids));

    private NewsOrganisation AddOrganisation(Action<CatalogueIndexingSource>? indexing = null, string? name = null)
    {
        var organisation = new NewsOrganisation(name ?? _fixture.CreateTitle());
        if (indexing != null)
        {
            organisation.Indexing = new CatalogueIndexingSource();
            indexing(organisation.Indexing);
        }

        _organisations.Add(organisation);
        return organisation;
    }

    private TvShow AddShow(Action<CatalogueIndexingSource>? indexing = null, string? name = null)
    {
        var show = new TvShow(name ?? _fixture.CreateTitle());
        if (indexing != null)
        {
            show.Indexing = new CatalogueIndexingSource();
            indexing(show.Indexing);
        }

        _shows.Add(show);
        return show;
    }

    private NewsShow AddNewsShow(
        NewsOrganisation organisation,
        Action<CatalogueIndexingSource>? indexing = null,
        string? name = null,
        string? additionalChannelId = null)
    {
        var show = new NewsShow(name ?? _fixture.CreateTitle())
        {
            NewsOrganisationId = organisation.Id,
            NewsOrganisationName = organisation.Name
        };
        if (indexing != null)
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

    private void VerifyTitleRouteChannelIdWarning(string channelId) =>
        _mocker.GetMock<ILogger<EpisodeUrlRouter>>().Verify(
            x => x.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, _) => IsTitleRouteChannelIdWarning(v!.ToString(), channelId)),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);

    private static bool IsTitleRouteChannelIdWarning(string? text, string channelId) =>
        text is not null
        && text.Contains(channelId, StringComparison.Ordinal)
        && text.Contains("read-only", StringComparison.OrdinalIgnoreCase)
        && text.Contains("admin API", StringComparison.OrdinalIgnoreCase)
        && !text.Contains("set youTubeChannelId on", StringComparison.Ordinal);

    private void VerifyRoutedTo(Guid parentId, Times times) =>
        _mocker.GetMock<ICatalogueParentSubmitter>().Verify(
            s => s.Submit(
                It.Is<CatalogueParentMatch>(m => m.Parent.Id == parentId),
                It.IsAny<Uri>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<SubmitOptions>()),
            times);

    private void VerifyNoPodcastPipeline() =>
        _mocker.GetMock<ICategorisedItemProcessor>().Verify(
            p => p.ProcessCategorisedItem(It.IsAny<CategorisedItem>(), It.IsAny<SubmitOptions>()),
            Times.Never);

    [Fact(DisplayName =
        "A NewsPodcast parent is not a submit parent yet: looking one up by id finds nothing, even when a TV show has that id, because it must never be filed as a TV show.")]
    public async Task news_podcast_kind_finds_no_parent()
    {
        // Arrange
        var show = AddShow();

        // Act
        var match = await _mocker.Get<ICatalogueParentLookup>().FindById(CatalogueParentKind.NewsPodcast, show.Id);

        // Assert
        match.Should().BeNull();
    }

    [Fact(DisplayName =
        "A YouTube URL whose channel no podcast owns, but a news organisation's indexing does, is stored under the organisation and never reaches the podcast pipeline.")]
    public async Task channel_owned_by_news_organisation_routes_there()
    {
        // Arrange
        var channelId = _fixture.CreateYouTubeChannelId();
        var organisation = AddOrganisation(i => i.YouTubeChannelId = channelId);
        var url = YouTubeUrl();
        OwnerIs(url, null, new EpisodeUrlOwnerIds(YouTubeChannelId: channelId));
        var expected = new SubmitResult(SubmitResultState.Created, SubmitResultState.None,
            ContentKind: SubmitClassification.NewsReport, PlayableId: _fixture.CreateGuid());
        _mocker.GetMock<ICatalogueParentSubmitter>()
            .Setup(s => s.Submit(It.IsAny<CatalogueParentMatch>(), url, It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(expected);
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        var result = await sut.Submit(url, new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        result.Should().Be(expected);
        VerifyRoutedTo(organisation.Id, Times.Once());
        VerifyNoPodcastPipeline();
    }

    [Fact(DisplayName =
        "A YouTube URL whose channel a news show's indexing owns, but no podcast and no organisation does, is stored under the show as a news report and never reaches the podcast pipeline.")]
    public async Task channel_owned_by_news_show_routes_there()
    {
        // Arrange
        var channelId = _fixture.CreateYouTubeChannelId();
        var organisation = AddOrganisation();
        var show = AddNewsShow(organisation, i => i.YouTubeChannelId = channelId);
        var url = YouTubeUrl();
        OwnerIs(url, null, new EpisodeUrlOwnerIds(YouTubeChannelId: channelId));
        var expected = new SubmitResult(SubmitResultState.Created, SubmitResultState.None,
            ContentKind: SubmitClassification.NewsReport, PlayableId: _fixture.CreateGuid());
        _mocker.GetMock<ICatalogueParentSubmitter>()
            .Setup(s => s.Submit(It.IsAny<CatalogueParentMatch>(), url, It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(expected);
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        var result = await sut.Submit(url, new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        result.Should().Be(expected);
        VerifyRoutedTo(show.Id, Times.Once());
        VerifyRoutedTo(organisation.Id, Times.Never());
        VerifyNoPodcastPipeline();
    }

    [Fact(DisplayName =
        "A YouTube URL whose channel is only a news show's additional YouTube channel is stored under the show, because the show owns its extra channel as it owns its main channel.")]
    public async Task channel_only_on_news_show_additional_routes_there()
    {
        // Arrange
        var channelId = _fixture.CreateYouTubeChannelId();
        var organisation = AddOrganisation();
        var show = AddNewsShow(organisation, additionalChannelId: channelId);
        var url = YouTubeUrl();
        OwnerIs(url, null, new EpisodeUrlOwnerIds(YouTubeChannelId: channelId));
        var expected = new SubmitResult(SubmitResultState.Created, SubmitResultState.None,
            ContentKind: SubmitClassification.NewsReport, PlayableId: _fixture.CreateGuid());
        _mocker.GetMock<ICatalogueParentSubmitter>()
            .Setup(s => s.Submit(It.IsAny<CatalogueParentMatch>(), url, It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(expected);
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        var result = await sut.Submit(url, new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        result.Should().Be(expected);
        VerifyRoutedTo(show.Id, Times.Once());
        VerifyRoutedTo(organisation.Id, Times.Never());
        VerifyNoPodcastPipeline();
    }

    [Fact(DisplayName =
        "FindOwningParent (#1609): an unclaimed news organisation or TV show named like the YouTube channel title " +
        "does not get the URL — channel-title matching is retired; the URL goes to the podcast pipeline until the " +
        "desk holds the channel id (main or additionalYouTubeChannels).")]
    public async Task unclaimed_parent_named_like_channel_title_does_not_get_url()
    {
        // Arrange
        var name = "Synthetic Outlet " + _fixture.CreateTitle();
        var organisation = AddOrganisation(name: name);
        var otherName = "Synthetic Drama " + _fixture.CreateTitle();
        var show = AddShow(i => i.SpotifyId = _fixture.CreateSpotifyId(), otherName);
        var organisationUrl = YouTubeUrl();
        var showUrl = YouTubeUrl();
        OwnerIs(organisationUrl, null,
            new EpisodeUrlOwnerIds(YouTubeChannelId: _fixture.CreateYouTubeChannelId(),
                YouTubeChannelTitle: name.ToUpperInvariant()));
        OwnerIs(showUrl, null,
            new EpisodeUrlOwnerIds(YouTubeChannelId: _fixture.CreateYouTubeChannelId(),
                YouTubeChannelTitle: " " + otherName + " "));
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        await sut.Submit(organisationUrl, new IndexingContext(), new SubmitOptions(null, true));
        await sut.Submit(showUrl, new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        VerifyRoutedTo(organisation.Id, Times.Never());
        VerifyRoutedTo(show.Id, Times.Never());
        _mocker.GetMock<IUrlCategoriser>().Verify(c => c.Categorise(
                null, organisationUrl, It.IsAny<IndexingContext>(),
                It.IsAny<bool>(), It.IsAny<NonPodcastServiceItemMetaData?>(), It.IsAny<bool>()),
            Times.Once);
        _mocker.GetMock<IUrlCategoriser>().Verify(c => c.Categorise(
                null, showUrl, It.IsAny<IndexingContext>(),
                It.IsAny<bool>(), It.IsAny<NonPodcastServiceItemMetaData?>(), It.IsAny<bool>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "FindOwningParent (#1609): with no channel-id owner, FindOwningParent never logs the old title-route " +
        "youTubeChannelId warning — title-unclaimed matching is gone, so that warning path is unreachable.")]
    public async Task find_owning_parent_never_logs_title_route_channel_id_warning()
    {
        // Arrange
        var name = "Synthetic Outlet " + _fixture.CreateTitle();
        var organisation = AddOrganisation(name: name);
        var channelId = _fixture.CreateYouTubeChannelId();
        var url = YouTubeUrl();
        OwnerIs(url, null,
            new EpisodeUrlOwnerIds(YouTubeChannelId: channelId, YouTubeChannelTitle: name));
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        await sut.Submit(url, new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        VerifyRoutedTo(organisation.Id, Times.Never());
        organisation.Indexing.Should().BeNull();
        _mocker.GetMock<ILogger<EpisodeUrlRouter>>().Verify(
            x => x.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, _) => IsTitleRouteChannelIdWarning(v!.ToString(), channelId)),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "A parent named like the channel title but claiming a different YouTube channel is skipped: the URL goes to the podcast pipeline.")]
    public async Task parent_claiming_another_channel_is_skipped_by_title()
    {
        // Arrange
        var name = "Synthetic Outlet " + _fixture.CreateTitle();
        var organisation = AddOrganisation(i => i.YouTubeChannelId = _fixture.CreateYouTubeChannelId(), name);
        var url = YouTubeUrl();
        OwnerIs(url, null,
            new EpisodeUrlOwnerIds(YouTubeChannelId: _fixture.CreateYouTubeChannelId(), YouTubeChannelTitle: name));
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        await sut.Submit(url, new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        VerifyRoutedTo(organisation.Id, Times.Never());
        _mocker.GetMock<IUrlCategoriser>().Verify(c => c.Categorise(
                null, url, It.IsAny<IndexingContext>(),
                It.IsAny<bool>(), It.IsAny<NonPodcastServiceItemMetaData?>(), It.IsAny<bool>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "FindOwningParent (#1609): several unclaimed parents named like the channel title are not matched and do " +
        "not raise AmbiguousParentNameException — title matching is retired, so the URL goes to the podcast pipeline.")]
    public async Task many_unclaimed_parents_by_title_are_not_matched()
    {
        // Arrange
        var name = "Synthetic Shared " + _fixture.CreateTitle();
        var organisation = AddOrganisation(name: name);
        var show = AddShow(i => i.YouTubeChannelId = string.Empty, name.ToLowerInvariant());
        AddShow(i => i.YouTubeChannelId = _fixture.CreateYouTubeChannelId(), name);
        var url = YouTubeUrl();
        OwnerIs(url, null,
            new EpisodeUrlOwnerIds(YouTubeChannelId: _fixture.CreateYouTubeChannelId(), YouTubeChannelTitle: name));
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        await sut.Submit(url, new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        VerifyRoutedTo(organisation.Id, Times.Never());
        VerifyRoutedTo(show.Id, Times.Never());
        _mocker.GetMock<IUrlCategoriser>().Verify(c => c.Categorise(
                null, url, It.IsAny<IndexingContext>(),
                It.IsAny<bool>(), It.IsAny<NonPodcastServiceItemMetaData?>(), It.IsAny<bool>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "FindOwningParent (#1609): a TV show whose indexing has an empty-string YouTube channel id is not matched " +
        "by channel title — the URL goes to the podcast pipeline until the channel id is persisted.")]
    public async Task parent_with_empty_channel_id_is_not_matched_by_title()
    {
        // Arrange
        var name = "Synthetic Drama " + _fixture.CreateTitle();
        var show = AddShow(i => i.YouTubeChannelId = string.Empty, name);
        var url = YouTubeUrl();
        OwnerIs(url, null,
            new EpisodeUrlOwnerIds(YouTubeChannelId: _fixture.CreateYouTubeChannelId(), YouTubeChannelTitle: name));
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        await sut.Submit(url, new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        VerifyRoutedTo(show.Id, Times.Never());
        _mocker.GetMock<IUrlCategoriser>().Verify(c => c.Categorise(
                null, url, It.IsAny<IndexingContext>(),
                It.IsAny<bool>(), It.IsAny<NonPodcastServiceItemMetaData?>(), It.IsAny<bool>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "FindOwningParent (#1609): neither a removed nor a live parent named like the channel title gets the URL " +
        "by title alone — the URL goes to the podcast pipeline.")]
    public async Task parents_named_like_channel_title_are_not_matched()
    {
        // Arrange
        var name = "Synthetic Outlet " + _fixture.CreateTitle();
        var removed = AddOrganisation(name: name);
        removed.Removed = true;
        var active = AddShow(name: name);
        var activeUrl = YouTubeUrl();
        OwnerIs(activeUrl, null,
            new EpisodeUrlOwnerIds(YouTubeChannelId: _fixture.CreateYouTubeChannelId(), YouTubeChannelTitle: name));
        var lonelyName = "Synthetic Gone " + _fixture.CreateTitle();
        var lonelyRemoved = AddOrganisation(name: lonelyName);
        lonelyRemoved.Removed = true;
        var lonelyUrl = YouTubeUrl();
        OwnerIs(lonelyUrl, null,
            new EpisodeUrlOwnerIds(YouTubeChannelId: _fixture.CreateYouTubeChannelId(),
                YouTubeChannelTitle: lonelyName));
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        await sut.Submit(activeUrl, new IndexingContext(), new SubmitOptions(null, true));
        var lonelyResult = await sut.Submit(lonelyUrl, new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        VerifyRoutedTo(active.Id, Times.Never());
        VerifyRoutedTo(removed.Id, Times.Never());
        VerifyRoutedTo(lonelyRemoved.Id, Times.Never());
        lonelyResult.PodcastResult.Should().NotBe(SubmitResultState.PodcastRemoved);
        _mocker.GetMock<IUrlCategoriser>().Verify(c => c.Categorise(
                null, lonelyUrl, It.IsAny<IndexingContext>(),
                It.IsAny<bool>(), It.IsAny<NonPodcastServiceItemMetaData?>(), It.IsAny<bool>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "A podcast that owns the channel still gets the URL even when an unclaimed parent is named like the channel title.")]
    public async Task podcast_owner_wins_over_title_fallback()
    {
        // Arrange
        var name = "Synthetic Outlet " + _fixture.CreateTitle();
        var channelId = _fixture.CreateYouTubeChannelId();
        var organisation = AddOrganisation(name: name);
        var podcast = _fixture.CreatePodcast(p => p.YouTubeChannelId = channelId);
        var url = YouTubeUrl();
        OwnerIs(url, podcast, new EpisodeUrlOwnerIds(YouTubeChannelId: channelId, YouTubeChannelTitle: name));
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        await sut.Submit(url, new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        VerifyRoutedTo(organisation.Id, Times.Never());
        _mocker.GetMock<IUrlCategoriser>().Verify(c => c.Categorise(
                It.Is<Podcast?>(p => p != null && p.Id == podcast.Id), url, It.IsAny<IndexingContext>(),
                It.IsAny<bool>(), It.IsAny<NonPodcastServiceItemMetaData?>(), It.IsAny<bool>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "When a podcast owns the channel it still gets the URL, even if a news organisation has the same channel id.")]
    public async Task podcast_owner_wins_over_parent()
    {
        // Arrange
        var channelId = _fixture.CreateYouTubeChannelId();
        var organisation = AddOrganisation(i => i.YouTubeChannelId = channelId);
        var podcast = _fixture.CreatePodcast(p => p.YouTubeChannelId = channelId);
        var url = YouTubeUrl();
        OwnerIs(url, podcast, new EpisodeUrlOwnerIds(YouTubeChannelId: channelId));
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        await sut.Submit(url, new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        VerifyRoutedTo(organisation.Id, Times.Never());
        _mocker.GetMock<IUrlCategoriser>().Verify(c => c.Categorise(
                It.Is<Podcast?>(p => p != null && p.Id == podcast.Id), url, It.IsAny<IndexingContext>(),
                It.IsAny<bool>(), It.IsAny<NonPodcastServiceItemMetaData?>(), It.IsAny<bool>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "With create-podcast set, a channel a TV show owns is still stored under the show: no podcast is created for it.")]
    public async Task create_podcast_never_creates_for_owned_channel()
    {
        // Arrange
        var channelId = _fixture.CreateYouTubeChannelId();
        var show = AddShow(i => i.YouTubeChannelId = channelId);
        var url = YouTubeUrl();
        OwnerIs(url, null, new EpisodeUrlOwnerIds(YouTubeChannelId: channelId));
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        await sut.Submit(url, new IndexingContext(), new SubmitOptions(null, true, CreatePodcast: true));

        // Assert
        VerifyRoutedTo(show.Id, Times.Once());
        VerifyNoPodcastPipeline();
        _mocker.GetMock<IPodcastAndEpisodeFactory>().Verify(
            f => f.CreatePodcastWithEpisode(It.IsAny<CategorisedItem>(), It.IsAny<string?>()), Times.Never);
    }

    [Fact(DisplayName =
        "A name that no podcast has but a TV show has (any case) targets the show.")]
    public async Task name_targets_tv_show_when_no_podcast_has_it()
    {
        // Arrange
        var name = "Synthetic Drama " + _fixture.CreateTitle();
        var show = AddShow(name: name);
        var url = YouTubeUrl();
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        await sut.Submit(url, new IndexingContext(), new SubmitOptions(null, true, PodcastName: name.ToUpperInvariant()));

        // Assert
        VerifyRoutedTo(show.Id, Times.Once());
        VerifyNoPodcastPipeline();
    }

    [Fact(DisplayName =
        "A name shared by a news organisation and a TV show is a 409-style ambiguity carrying both ids.")]
    public async Task name_shared_across_kinds_is_ambiguous()
    {
        // Arrange
        var name = "Synthetic Shared " + _fixture.CreateTitle();
        var organisation = AddOrganisation(name: name);
        var show = AddShow(name: name);
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        var act = () => sut.Submit(YouTubeUrl(), new IndexingContext(), new SubmitOptions(null, true, PodcastName: name));

        // Assert
        var ex = await act.Should().ThrowAsync<AmbiguousParentNameException>();
        ex.Which.ParentIds.Should().BeEquivalentTo([organisation.Id, show.Id]);
        VerifyNoPodcastPipeline();
    }

    [Fact(DisplayName =
        "A name no podcast or parent has, on a channel a news organisation owns, goes to the organisation instead of creating a podcast with that name.")]
    public async Task unknown_name_on_owned_channel_routes_by_channel()
    {
        // Arrange
        var channelId = _fixture.CreateYouTubeChannelId();
        var organisation = AddOrganisation(i => i.YouTubeChannelId = channelId);
        var url = YouTubeUrl();
        OwnerIs(url, null, new EpisodeUrlOwnerIds(YouTubeChannelId: channelId));
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        await sut.Submit(url, new IndexingContext(), new SubmitOptions(null, true, PodcastName: _fixture.CreateTitle()));

        // Assert
        VerifyRoutedTo(organisation.Id, Times.Once());
        VerifyNoPodcastPipeline();
    }

    [Fact(DisplayName =
        "An id that is not a podcast but is a news organisation targets it; an id that is neither is still podcast-not-found.")]
    public async Task id_targets_parent_or_not_found()
    {
        // Arrange
        var organisation = AddOrganisation();
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        await sut.Submit(YouTubeUrl(), new IndexingContext(), new SubmitOptions(organisation.Id, true));
        var missing = () => sut.Submit(YouTubeUrl(), new IndexingContext(), new SubmitOptions(_fixture.CreateGuid(), true));

        // Assert
        VerifyRoutedTo(organisation.Id, Times.Once());
        await missing.Should().ThrowAsync<SubmitPodcastNotFoundException>();
    }

    [Fact(DisplayName =
        "A removed news organisation also blocks submits to its live news shows (whether routed by channel, targeted " +
        "by id, or targeted as ParentKind NewsShow), returning PodcastRemoved and storing nothing (#1644).")]
    public async Task live_news_show_under_removed_organisation_returns_podcast_removed()
    {
        // Arrange
        var channelId = _fixture.CreateYouTubeChannelId();
        var organisation = AddOrganisation();
        organisation.Removed = true;
        var show = AddNewsShow(organisation, i => i.YouTubeChannelId = channelId);
        var url = YouTubeUrl();
        OwnerIs(url, null, new EpisodeUrlOwnerIds(YouTubeChannelId: channelId));
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        var byRoute = await sut.Submit(url, new IndexingContext(), new SubmitOptions(null, true));
        var byPodcastId = await sut.Submit(url, new IndexingContext(), new SubmitOptions(show.Id, true));
        var byExplicitTarget = await sut.Submit(url, new IndexingContext(), new SubmitOptions(null, true,
            Parent: new CatalogueParentTarget(CatalogueParentKind.NewsShow, show.Id, show.Name)));

        // Assert
        byRoute.PodcastResult.Should().Be(SubmitResultState.PodcastRemoved);
        byRoute.ContentKind.Should().Be(SubmitClassification.NewsReport);
        byPodcastId.PodcastResult.Should().Be(SubmitResultState.PodcastRemoved);
        byPodcastId.ContentKind.Should().Be(SubmitClassification.NewsReport);
        byExplicitTarget.PodcastResult.Should().Be(SubmitResultState.PodcastRemoved);
        byExplicitTarget.ContentKind.Should().Be(SubmitClassification.NewsReport);
        VerifyRoutedTo(show.Id, Times.Never());
        VerifyNoPodcastPipeline();
    }

    [Fact(DisplayName =
        "A removed owning parent returns podcast-removed and stores nothing.")]
    public async Task removed_parent_stores_nothing()
    {
        // Arrange
        var channelId = _fixture.CreateYouTubeChannelId();
        var organisation = AddOrganisation(i => i.YouTubeChannelId = channelId);
        organisation.Removed = true;
        var url = YouTubeUrl();
        OwnerIs(url, null, new EpisodeUrlOwnerIds(YouTubeChannelId: channelId));
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        var result = await sut.Submit(url, new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        result.PodcastResult.Should().Be(SubmitResultState.PodcastRemoved);
        result.ContentKind.Should().Be(SubmitClassification.NewsReport);
        VerifyRoutedTo(organisation.Id, Times.Never());
        VerifyNoPodcastPipeline();
    }

    [Fact(DisplayName =
        "A non-podcast-platform URL (BBC, other sites) is never routed by parent name: the existing catalogue-kind flow handles it.")]
    public async Task non_platform_url_is_not_routed()
    {
        // Arrange
        var name = "Synthetic Outlet " + _fixture.CreateTitle();
        AddOrganisation(name: name);
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        await sut.Submit(new Uri($"https://example.com/{_fixture.CreateYouTubeId()}"), new IndexingContext(),
            new SubmitOptions(null, true, PodcastName: name));

        // Assert
        _mocker.GetMock<ICatalogueParentSubmitter>().Verify(s => s.Submit(It.IsAny<CatalogueParentMatch>(),
            It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()), Times.Never);
    }

    [Fact(DisplayName =
        "Owner lookup matches Spotify show ids and Apple podcast ids in indexing, and two channel-wide parents on one channel are ambiguous unless one is auto-indexed or the other is playlist-scoped.")]
    public async Task owner_lookup_rules()
    {
        // Arrange
        var spotifyId = _fixture.CreateSpotifyId();
        var appleId = _fixture.CreateAppleId();
        var channelId = _fixture.CreateYouTubeChannelId();
        var spotifyShow = AddShow(i => i.SpotifyId = spotifyId);
        var appleOrganisation = AddOrganisation(i => i.AppleId = appleId);
        var channelWide = AddOrganisation(i => i.YouTubeChannelId = channelId);
        var playlistScoped = AddShow(i =>
        {
            i.YouTubeChannelId = channelId;
            i.YouTubePlaylistId = _fixture.CreateYouTubePlaylistId();
        });
        var sut = _mocker.Get<ICatalogueParentLookup>();

        // Act
        var bySpotify = await sut.FindByOwner(new EpisodeUrlOwnerIds(SpotifyShowId: spotifyId));
        var byApple = await sut.FindByOwner(new EpisodeUrlOwnerIds(ApplePodcastId: appleId));
        var byChannel = await sut.FindByOwner(new EpisodeUrlOwnerIds(YouTubeChannelId: channelId));
        var none = await sut.FindByOwner(EpisodeUrlOwnerIds.None);
        var secondChannelWide = AddShow(i => i.YouTubeChannelId = channelId);
        var ambiguous = () => sut.FindByOwner(new EpisodeUrlOwnerIds(YouTubeChannelId: channelId));

        // Assert
        bySpotify!.Parent.Id.Should().Be(spotifyShow.Id);
        bySpotify.Kind.Should().Be(CatalogueParentKind.TvShow);
        byApple!.Parent.Id.Should().Be(appleOrganisation.Id);
        byChannel!.Parent.Id.Should().Be(channelWide.Id);
        playlistScoped.Id.Should().NotBe(byChannel.Parent.Id);
        none.Should().BeNull();
        (await ambiguous.Should().ThrowAsync<AmbiguousParentNameException>())
            .Which.ParentIds.Should().BeEquivalentTo([channelWide.Id, secondChannelWide.Id]);
        secondChannelWide.Indexing!.IndexAllEpisodes = true;
        (await sut.FindByOwner(new EpisodeUrlOwnerIds(YouTubeChannelId: channelId)))!.Parent.Id
            .Should().Be(secondChannelWide.Id);
    }

    [Fact(DisplayName =
        "With a video URL, a playlist-scoped parent whose playlist contains the video wins over a channel-wide peer on the same channel, because playlist membership splits shared YouTube channels.")]
    public async Task owner_lookup_with_url_playlist_member_beats_channel_wide()
    {
        // Arrange
        var channelId = _fixture.CreateYouTubeChannelId();
        var playlistId = _fixture.CreateYouTubePlaylistId();
        var videoId = _fixture.CreateYouTubeId();
        var url = new Uri($"https://www.youtube.com/watch?v={videoId}");
        AddOrganisation(i => i.YouTubeChannelId = channelId);
        var playlistScoped = AddShow(i =>
        {
            i.YouTubeChannelId = channelId;
            i.YouTubePlaylistId = playlistId;
        });
        _mocker.GetMock<IYouTubePlaylistMembership>()
            .Setup(m => m.IsVideoInPlaylist(
                It.IsAny<IYouTubeServiceWrapper>(), playlistId, It.IsAny<Uri>(), It.IsAny<bool>()))
            .ReturnsAsync(true);
        var sut = _mocker.Get<ICatalogueParentLookup>();

        // Act
        var match = await sut.FindByOwner(
            new EpisodeUrlOwnerIds(YouTubeChannelId: channelId),
            url,
            new IndexingContext());

        // Assert
        match!.Parent.Id.Should().Be(playlistScoped.Id);
    }

    [Fact(DisplayName =
        "With a video URL, when the playlist-scoped parent's playlist does not contain the video, the channel-wide parent keeps it.")]
    public async Task owner_lookup_with_url_missed_playlist_falls_back_to_channel_wide()
    {
        // Arrange
        var channelId = _fixture.CreateYouTubeChannelId();
        var playlistId = _fixture.CreateYouTubePlaylistId();
        var videoId = _fixture.CreateYouTubeId();
        var url = new Uri($"https://www.youtube.com/watch?v={videoId}");
        var channelWide = AddOrganisation(i => i.YouTubeChannelId = channelId);
        AddShow(i =>
        {
            i.YouTubeChannelId = channelId;
            i.YouTubePlaylistId = playlistId;
        });
        _mocker.GetMock<IYouTubePlaylistMembership>()
            .Setup(m => m.IsVideoInPlaylist(
                It.IsAny<IYouTubeServiceWrapper>(), playlistId, It.IsAny<Uri>(), It.IsAny<bool>()))
            .ReturnsAsync(false);
        var sut = _mocker.Get<ICatalogueParentLookup>();

        // Act
        var match = await sut.FindByOwner(
            new EpisodeUrlOwnerIds(YouTubeChannelId: channelId),
            url,
            new IndexingContext());

        // Assert
        match!.Parent.Id.Should().Be(channelWide.Id);
    }

    [Fact(DisplayName =
        "Times Radio shape (#1568): when a channel-wide parent holds the YouTube channel id but its name is not the " +
        "channel title, and exactly one live parent has that exact title (even with a stale other channel id), the " +
        "title-named parent gets the URL.")]
    public async Task channel_wide_owner_whose_name_mismatches_channel_title_defers_to_exact_title_parent()
    {
        // Arrange
        var channelId = _fixture.CreateYouTubeChannelId();
        var titleName = "Synthetic Radio " + _fixture.CreateTitle();
        var mismatchedHolder = AddOrganisation(
            i => i.YouTubeChannelId = channelId,
            name: "Synthetic Broadsheet " + _fixture.CreateTitle());
        var titleNamed = AddOrganisation(
            i => i.YouTubeChannelId = _fixture.CreateYouTubeChannelId(),
            name: titleName);
        var sut = _mocker.Get<ICatalogueParentLookup>();

        // Act
        var match = await sut.FindByOwner(
            new EpisodeUrlOwnerIds(YouTubeChannelId: channelId, YouTubeChannelTitle: titleName));

        // Assert
        match!.Parent.Id.Should().Be(titleNamed.Id);
        match.Parent.Id.Should().NotBe(mismatchedHolder.Id);
    }

    [Fact(DisplayName =
        "Desk + brand channel (#1609): when a news organisation holds the YouTube channel as additionalYouTubeChannels " +
        "and a foreign live parent is named exactly like the channel title, the desk keeps the URL — #1568 must not " +
        "steal AU A Current Affair clips from 9 News Australia onto US Twentieth Television.")]
    public async Task additional_channel_desk_is_not_overridden_by_foreign_channel_title_namesake()
    {
        // Arrange
        var channelId = _fixture.CreateYouTubeChannelId();
        var channelTitle = "Synthetic Current Affair " + _fixture.CreateTitle();
        var desk = AddOrganisation(
            i => i.YouTubeChannelId = _fixture.CreateYouTubeChannelId(),
            name: "Synthetic Nine Desk " + _fixture.CreateTitle());
        desk.AdditionalYouTubeChannels = [AdditionalYouTubeChannel.ChannelWide(channelId)];
        var foreignNamesake = AddOrganisation(
            i => i.YouTubeChannelId = _fixture.CreateYouTubeChannelId(),
            name: channelTitle);
        var sut = _mocker.Get<ICatalogueParentLookup>();

        // Act
        var match = await sut.FindByOwner(
            new EpisodeUrlOwnerIds(YouTubeChannelId: channelId, YouTubeChannelTitle: channelTitle));

        // Assert
        match!.Parent.Id.Should().Be(desk.Id);
        match.Parent.Id.Should().NotBe(foreignNamesake.Id);
    }

    [Fact(DisplayName =
        "A playlist-scoped parent whose playlist contains the video keeps it even when another parent is named " +
        "exactly like the YouTube channel title (#1568 must not steal Times Investigates / show-on-shared-channel).")]
    public async Task playlist_membership_winner_is_not_overridden_by_channel_title_name()
    {
        // Arrange
        var channelId = _fixture.CreateYouTubeChannelId();
        var playlistId = _fixture.CreateYouTubePlaylistId();
        var titleName = "Synthetic Radio " + _fixture.CreateTitle();
        var url = new Uri($"https://www.youtube.com/watch?v={_fixture.CreateYouTubeId()}");
        AddOrganisation(i => i.YouTubeChannelId = channelId, name: "Synthetic Broadsheet " + _fixture.CreateTitle());
        var playlistScoped = AddOrganisation(
            i =>
            {
                i.YouTubeChannelId = channelId;
                i.YouTubePlaylistId = playlistId;
            },
            name: "Synthetic Investigates " + _fixture.CreateTitle());
        AddOrganisation(i => i.YouTubeChannelId = _fixture.CreateYouTubeChannelId(), name: titleName);
        _mocker.GetMock<IYouTubePlaylistMembership>()
            .Setup(m => m.IsVideoInPlaylist(
                It.IsAny<IYouTubeServiceWrapper>(), playlistId, It.IsAny<Uri>(), It.IsAny<bool>()))
            .ReturnsAsync(true);
        var sut = _mocker.Get<ICatalogueParentLookup>();

        // Act
        var match = await sut.FindByOwner(
            new EpisodeUrlOwnerIds(YouTubeChannelId: channelId, YouTubeChannelTitle: titleName),
            url,
            new IndexingContext());

        // Assert
        match!.Parent.Id.Should().Be(playlistScoped.Id);
    }

    [Fact(DisplayName =
        "Times Radio submit path (#1568): when a playlist-scoped peer on the shared channel misses membership " +
        "(IsVideoInPlaylist false), the channel-wide mismatched holder would win the channel-id tie, but the " +
        "exact-title parent with a different channel id still takes the URL.")]
    public async Task playlist_miss_then_channel_wide_mismatched_defers_to_exact_title_parent()
    {
        // Arrange
        var channelId = _fixture.CreateYouTubeChannelId();
        var playlistId = _fixture.CreateYouTubePlaylistId();
        var titleName = "Synthetic Radio " + _fixture.CreateTitle();
        var url = new Uri($"https://www.youtube.com/watch?v={_fixture.CreateYouTubeId()}");
        var mismatchedHolder = AddOrganisation(
            i => i.YouTubeChannelId = channelId,
            name: "Synthetic Broadsheet " + _fixture.CreateTitle());
        AddOrganisation(
            i =>
            {
                i.YouTubeChannelId = channelId;
                i.YouTubePlaylistId = playlistId;
            },
            name: "Synthetic Investigates " + _fixture.CreateTitle());
        var titleNamed = AddOrganisation(
            i => i.YouTubeChannelId = _fixture.CreateYouTubeChannelId(),
            name: titleName);
        _mocker.GetMock<IYouTubePlaylistMembership>()
            .Setup(m => m.IsVideoInPlaylist(
                It.IsAny<IYouTubeServiceWrapper>(), playlistId, It.IsAny<Uri>(), It.IsAny<bool>()))
            .ReturnsAsync(false);
        var sut = _mocker.Get<ICatalogueParentLookup>();

        // Act
        var match = await sut.FindByOwner(
            new EpisodeUrlOwnerIds(YouTubeChannelId: channelId, YouTubeChannelTitle: titleName),
            url,
            new IndexingContext());

        // Assert
        match!.Parent.Id.Should().Be(titleNamed.Id);
        match.Parent.Id.Should().NotBe(mismatchedHolder.Id);
    }

    [Fact(DisplayName =
        "When a channel-wide holder name mismatches the YouTube channel title, ambiguous exact-title names keep " +
        "the channel-id owner (#1568 fail-closed).")]
    public async Task ambiguous_exact_title_names_keep_channel_id_owner()
    {
        // Arrange
        var channelId = _fixture.CreateYouTubeChannelId();
        var titleName = "Synthetic Radio " + _fixture.CreateTitle();
        var channelWideHolder = AddOrganisation(
            i => i.YouTubeChannelId = channelId,
            name: "Synthetic Broadsheet " + _fixture.CreateTitle());
        AddOrganisation(i => i.YouTubeChannelId = _fixture.CreateYouTubeChannelId(), name: titleName);
        AddShow(i => i.YouTubeChannelId = _fixture.CreateYouTubeChannelId(), name: titleName);
        var sut = _mocker.Get<ICatalogueParentLookup>();

        // Act
        var match = await sut.FindByOwner(
            new EpisodeUrlOwnerIds(YouTubeChannelId: channelId, YouTubeChannelTitle: titleName));

        // Assert
        match!.Parent.Id.Should().Be(channelWideHolder.Id);
    }

    [Fact(DisplayName =
        "When a channel-wide holder name mismatches the YouTube channel title, a sole removed exact-title " +
        "namesake keeps the channel-id owner (#1568 fail-closed).")]
    public async Task sole_removed_exact_title_namesake_keeps_channel_id_owner()
    {
        // Arrange
        var channelId = _fixture.CreateYouTubeChannelId();
        var titleName = "Synthetic Radio " + _fixture.CreateTitle();
        var channelWideHolder = AddOrganisation(
            i => i.YouTubeChannelId = channelId,
            name: "Synthetic Broadsheet " + _fixture.CreateTitle());
        var removedNamesake = AddOrganisation(
            i => i.YouTubeChannelId = _fixture.CreateYouTubeChannelId(),
            name: titleName);
        removedNamesake.Removed = true;
        var sut = _mocker.Get<ICatalogueParentLookup>();

        // Act
        var match = await sut.FindByOwner(
            new EpisodeUrlOwnerIds(YouTubeChannelId: channelId, YouTubeChannelTitle: titleName));

        // Assert
        match!.Parent.Id.Should().Be(channelWideHolder.Id);
        match.Parent.Id.Should().NotBe(removedNamesake.Id);
    }

    [Fact(DisplayName =
        "When the channel-wide owner's name already equals the YouTube channel title, it keeps the URL even if " +
        "another parent also claims a different channel.")]
    public async Task channel_wide_owner_matching_channel_title_is_not_overridden()
    {
        // Arrange
        var channelId = _fixture.CreateYouTubeChannelId();
        var titleName = "Synthetic Outlet " + _fixture.CreateTitle();
        var owner = AddOrganisation(i => i.YouTubeChannelId = channelId, name: titleName);
        AddOrganisation(
            i => i.YouTubeChannelId = _fixture.CreateYouTubeChannelId(),
            name: "Synthetic Other " + _fixture.CreateTitle());
        var sut = _mocker.Get<ICatalogueParentLookup>();

        // Act
        var match = await sut.FindByOwner(
            new EpisodeUrlOwnerIds(YouTubeChannelId: channelId, YouTubeChannelTitle: titleName));

        // Assert
        match!.Parent.Id.Should().Be(owner.Id);
    }

    [Fact(DisplayName =
        "With a video URL, when playlist membership cannot be checked, owner lookup fails closed so a submit does not guess the wrong parent.")]
    public async Task owner_lookup_with_url_unknown_membership_fails_closed()
    {
        // Arrange
        var channelId = _fixture.CreateYouTubeChannelId();
        var playlistId = _fixture.CreateYouTubePlaylistId();
        var videoId = _fixture.CreateYouTubeId();
        var url = new Uri($"https://www.youtube.com/watch?v={videoId}");
        AddOrganisation(i => i.YouTubeChannelId = channelId);
        AddShow(i =>
        {
            i.YouTubeChannelId = channelId;
            i.YouTubePlaylistId = playlistId;
        });
        _mocker.GetMock<IYouTubePlaylistMembership>()
            .Setup(m => m.IsVideoInPlaylist(
                It.IsAny<IYouTubeServiceWrapper>(), playlistId, It.IsAny<Uri>(), It.IsAny<bool>()))
            .ReturnsAsync((bool?)null);
        var sut = _mocker.Get<ICatalogueParentLookup>();

        // Act
        var act = () => sut.FindByOwner(
            new EpisodeUrlOwnerIds(YouTubeChannelId: channelId),
            url,
            new IndexingContext());

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Could not check*");
    }

    [Fact(DisplayName =
        "With a video URL, when every parent on the channel is playlist-scoped and none of their playlists contain the video, owner lookup returns null so a playlist-miss parent is never chosen.")]
    public async Task owner_lookup_with_url_all_playlist_misses_and_no_channel_wide_returns_null()
    {
        // Arrange
        var channelId = _fixture.CreateYouTubeChannelId();
        var firstPlaylistId = _fixture.CreateYouTubePlaylistId();
        var secondPlaylistId = _fixture.CreateYouTubePlaylistId();
        var videoId = _fixture.CreateYouTubeId();
        var url = new Uri($"https://www.youtube.com/watch?v={videoId}");
        AddOrganisation(i =>
        {
            i.YouTubeChannelId = channelId;
            i.YouTubePlaylistId = firstPlaylistId;
            i.IndexAllEpisodes = true;
        });
        AddShow(i =>
        {
            i.YouTubeChannelId = channelId;
            i.YouTubePlaylistId = secondPlaylistId;
        });
        _mocker.GetMock<IYouTubePlaylistMembership>()
            .Setup(m => m.IsVideoInPlaylist(
                It.IsAny<IYouTubeServiceWrapper>(), It.IsAny<string>(), It.IsAny<Uri>(), It.IsAny<bool>()))
            .ReturnsAsync(false);
        var sut = _mocker.Get<ICatalogueParentLookup>();

        // Act
        var match = await sut.FindByOwner(
            new EpisodeUrlOwnerIds(YouTubeChannelId: channelId),
            url,
            new IndexingContext());

        // Assert
        match.Should().BeNull();
    }

    /// <summary>
    /// Modelled on a news outlet's channel that also hosts one playlist-scoped podcast (a show of the outlet,
    /// not auto-indexed). Synthetic ids only.
    /// </summary>
    private (Podcast Show, NewsOrganisation Outlet, Uri Url) ArrangeSharedChannel()
    {
        var channelId = _fixture.CreateYouTubeChannelId();
        var outlet = AddOrganisation(i => i.YouTubeChannelId = channelId, name: "Synthetic News Network");
        var show = _fixture.CreatePodcast(p =>
        {
            p.Name = "Synthetic Scoop";
            p.PublisherName = "Synthetic News Network";
            p.YouTubeChannelId = channelId;
            p.YouTubePlaylistId = _fixture.CreateYouTubePlaylistId();
            p.YouTubePublicationOffset = TimeSpan.FromHours(1).Ticks;
            p.IndexAllEpisodes = false;
        });
        _podcasts = [show];
        var url = YouTubeUrl();
        OwnerIs(url, show, new EpisodeUrlOwnerIds(YouTubeChannelId: channelId));
        return (show, outlet, url);
    }

    private void InPlaylist(Podcast podcast, Uri url, bool? inPlaylist) =>
        _mocker.GetMock<IPodcastService>()
            .Setup(s => s.IsVideoInPodcastPlaylist(
                It.Is<Podcast>(p => p.Id == podcast.Id), url, It.IsAny<IndexingContext>(), It.IsAny<string?>()))
            .ReturnsAsync(inPlaylist);

    [Fact(DisplayName =
        "Shared channel: a video that is not in the playlist-scoped podcast's playlist goes to the news organisation that owns the channel, not the podcast.")]
    public async Task shared_channel_video_outside_playlist_goes_to_outlet()
    {
        // Arrange
        var (show, outlet, url) = ArrangeSharedChannel();
        InPlaylist(show, url, false);
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        await sut.Submit(url, new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        VerifyRoutedTo(outlet.Id, Times.Once());
        VerifyNoPodcastPipeline();
        _mocker.GetMock<IUrlCategoriser>().Verify(c => c.Categorise(
                It.Is<Podcast?>(p => p != null && p.Id == show.Id), It.IsAny<Uri>(), It.IsAny<IndexingContext>(),
                It.IsAny<bool>(), It.IsAny<NonPodcastServiceItemMetaData?>(), It.IsAny<bool>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "Shared channel: a video in the podcast's playlist stays with the podcast.")]
    public async Task shared_channel_video_in_playlist_stays_with_podcast()
    {
        // Arrange
        var (show, outlet, url) = ArrangeSharedChannel();
        InPlaylist(show, url, true);
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        await sut.Submit(url, new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        VerifyRoutedTo(outlet.Id, Times.Never());
        _mocker.GetMock<IUrlCategoriser>().Verify(c => c.Categorise(
                It.Is<Podcast?>(p => p != null && p.Id == show.Id), url, It.IsAny<IndexingContext>(),
                It.IsAny<bool>(), It.IsAny<NonPodcastServiceItemMetaData?>(), It.IsAny<bool>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "Shared channel: when playlist membership cannot be checked the submit fails without storing anything or creating a podcast.")]
    public async Task shared_channel_unknown_membership_fails_safely()
    {
        // Arrange
        var (show, outlet, url) = ArrangeSharedChannel();
        InPlaylist(show, url, null);
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        var act = () => sut.Submit(url, new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
        VerifyRoutedTo(outlet.Id, Times.Never());
        VerifyNoPodcastPipeline();
    }

    [Fact(DisplayName =
        "Shared channel: explicitly naming the playlist-scoped podcast still wins, without a playlist check.")]
    public async Task shared_channel_explicit_podcast_name_wins()
    {
        // Arrange
        var (show, outlet, url) = ArrangeSharedChannel();
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        await sut.Submit(url, new IndexingContext(), new SubmitOptions(null, true, PodcastName: show.Name));

        // Assert
        VerifyRoutedTo(outlet.Id, Times.Never());
        _mocker.GetMock<IPodcastService>().Verify(s => s.IsVideoInPodcastPlaylist(
            It.IsAny<Podcast>(), It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<string?>()), Times.Never);
        _mocker.GetMock<IUrlCategoriser>().Verify(c => c.Categorise(
                It.Is<Podcast?>(p => p != null && p.Id == show.Id), url, It.IsAny<IndexingContext>(),
                It.IsAny<bool>(), It.IsAny<NonPodcastServiceItemMetaData?>(), It.IsAny<bool>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "A playlist-scoped podcast on a channel no news organisation or TV show owns keeps the URL as before, without a playlist check.")]
    public async Task playlist_scoped_podcast_without_parent_unchanged()
    {
        // Arrange
        var (show, outlet, url) = ArrangeSharedChannel();
        _organisations.Remove(outlet);
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        await sut.Submit(url, new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        _mocker.GetMock<IPodcastService>().Verify(s => s.IsVideoInPodcastPlaylist(
            It.IsAny<Podcast>(), It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<string?>()), Times.Never);
        _mocker.GetMock<IUrlCategoriser>().Verify(c => c.Categorise(
                It.Is<Podcast?>(p => p != null && p.Id == show.Id), url, It.IsAny<IndexingContext>(),
                It.IsAny<bool>(), It.IsAny<NonPodcastServiceItemMetaData?>(), It.IsAny<bool>()),
            Times.Once);
    }

    private (CatalogueParentSubmitter Sut, Episode Episode, Uri Url) ArrangeSubmitter(Uri? submitted = null)
    {
        var url = submitted ?? YouTubeUrl();
        var episode = _fixture.CreateEpisode(e =>
        {
            e.Services = new Dictionary<string, ServiceLink> { [ServiceKeys.YouTube] = new() { Url = url } };
        });
        ProcessorReturns(new SubmitResult(SubmitResultState.Created, SubmitResultState.None, Episode: episode));
        return (_mocker.CreateInstance<CatalogueParentSubmitter>(), episode, url);
    }

    private void ProcessorReturns(SubmitResult result) =>
        _mocker.GetMock<IPodcastProcessor>()
            .Setup(p => p.AddEpisodeToExistingPodcast(It.IsAny<CategorisedItem>()))
            .ReturnsAsync(result);

    private NewsReport StoreReport(NewsOrganisation organisation, Uri youTubeUrl)
    {
        var stored = new NewsReport(_fixture.CreateTitle())
        {
            Id = _fixture.CreateGuid(),
            Length = _fixture.CreateDuration(),
            Guests = [_fixture.CreateTitle(2)],
            Services = new Dictionary<string, ServiceLink> { [ServiceKeys.YouTube] = new() { Url = youTubeUrl } }
        };
        stored.SetNewsOrganisationProperties(organisation);
        _reports.Add(stored);
        return stored;
    }

    [Fact(DisplayName =
        "The parent submitter runs the URL as the parent's transient podcast, saves a NewsReport with the episode's id under the organisation, never saves a podcast or episode, and hands back what to index.")]
    public async Task parent_submitter_saves_news_report()
    {
        // Arrange
        var channelId = _fixture.CreateYouTubeChannelId();
        var organisation = AddOrganisation(i => i.YouTubeChannelId = channelId);
        var (sut, episode, url) = ArrangeSubmitter();

        // Act
        var result = await sut.Submit(CatalogueParentMatch.For(organisation), url, new IndexingContext(),
            new SubmitOptions(null, true));

        // Assert
        _mocker.GetMock<IUrlCategoriser>().Verify(c => c.Categorise(
                It.Is<Podcast>(p => p.Id == organisation.Id && p.YouTubeChannelId == channelId &&
                                    p.Name == organisation.Name),
                It.Is<IReadOnlyList<Episode>>(known => known.Count == 0),
                url, It.IsAny<IndexingContext>(), true, It.IsAny<NonPodcastServiceItemMetaData?>(), It.IsAny<bool>()),
            Times.Once);
        _reports.Should().ContainSingle();
        var report = _reports[0];
        report.Id.Should().Be(episode.Id);
        report.NewsOrganisationId.Should().Be(organisation.Id);
        report.Services![ServiceKeys.YouTube].Url.Should().Be(url);
        result.EpisodeResult.Should().Be(SubmitResultState.Created);
        result.ContentKind.Should().Be(SubmitClassification.NewsReport);
        result.PlayableId.Should().Be(episode.Id);
        result.Episode.Should().BeNull();
        result.CatalogueSearchSource!.Kind.Should().Be(CatalogueParentKind.NewsOrganisation);
        result.CatalogueSearchSource.Parent.Id.Should().Be(organisation.Id);
        result.CatalogueSearchSource.Episode.Id.Should().Be(episode.Id);
        _mocker.GetMock<IPodcastRepository>().Verify(r => r.Save(It.IsAny<Podcast>()), Times.Never);
        _mocker.GetMock<IEpisodeRepository>().Verify(r => r.Save(It.IsAny<Episode>()), Times.Never);
    }

    [Fact(DisplayName =
        "The parent submitter saves a TvShowEpisode for a TV show, even one without an indexing block.")]
    public async Task parent_submitter_saves_tv_episode()
    {
        // Arrange
        var show = AddShow();
        var (sut, episode, url) = ArrangeSubmitter();

        // Act
        var result = await sut.Submit(CatalogueParentMatch.For(show), url, new IndexingContext(),
            new SubmitOptions(null, true));

        // Assert
        _tvEpisodes.Should().ContainSingle().Which.TvShowId.Should().Be(show.Id);
        result.ContentKind.Should().Be(SubmitClassification.TvShowEpisode);
        result.CatalogueSearchSource!.Kind.Should().Be(CatalogueParentKind.TvShow);
        show.Indexing.Should().BeNull();
    }

    [Fact(DisplayName =
        "When the parent already has a playable with that URL, nothing is saved or indexed and its id is returned; with persist off nothing is saved either.")]
    public async Task parent_submitter_existing_or_dry_run()
    {
        // Arrange
        var organisation = AddOrganisation();
        var (sut, _, url) = ArrangeSubmitter();
        var stored = StoreReport(organisation, url);
        var other = AddOrganisation();

        // Act
        var existing = await sut.Submit(CatalogueParentMatch.For(organisation), url, new IndexingContext(),
            new SubmitOptions(null, true));
        var dryRun = await sut.Submit(CatalogueParentMatch.For(other), url, new IndexingContext(),
            new SubmitOptions(null, true, PersistToDatabase: false));

        // Assert
        existing.EpisodeResult.Should().Be(SubmitResultState.EpisodeAlreadyExists);
        existing.PlayableId.Should().Be(stored.Id);
        existing.CatalogueSearchSource.Should().BeNull();
        dryRun.EpisodeResult.Should().Be(SubmitResultState.Created);
        dryRun.CatalogueSearchSource.Should().BeNull();
        _reports.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "With enrich-only set, a URL that matches no stored playable creates nothing and returns no item, because discovery's extra URLs may only enrich the item the first URL stored, never add a second one.")]
    public async Task parent_submitter_enrich_only_never_creates()
    {
        // Arrange
        var organisation = AddOrganisation();
        var (sut, _, url) = ArrangeSubmitter();

        // Act
        var result = await sut.Submit(CatalogueParentMatch.For(organisation), url, new IndexingContext(),
            new SubmitOptions(null, true, EnrichOnly: true));

        // Assert
        result.EpisodeResult.Should().Be(SubmitResultState.None);
        result.PlayableId.Should().BeNull();
        result.CatalogueSearchSource.Should().BeNull();
        _reports.Should().BeEmpty();
        _mocker.GetMock<INewsReportRepository>().Verify(r => r.Save(It.IsAny<NewsReport>()), Times.Never);
    }

    [Theory(DisplayName =
        "When a curator cancels a service-link conflict for a URL filed under a news organisation or TV show, the " +
        "parent submitter categorises, processes and saves nothing (#1483).")]
    [InlineData(CatalogueParentKind.NewsOrganisation)]
    [InlineData(CatalogueParentKind.TvShow)]
    public async Task parent_submitter_cancel_saves_nothing(CatalogueParentKind kind)
    {
        // Arrange
        var parent = kind == CatalogueParentKind.NewsOrganisation
            ? CatalogueParentMatch.For(AddOrganisation())
            : CatalogueParentMatch.For(AddShow());
        var (sut, _, url) = ArrangeSubmitter();

        // Act
        var result = await sut.Submit(parent, url, new IndexingContext(),
            new SubmitOptions(null, true, ServiceLinkConflict: ServiceLinkConflictChoice.Cancel));

        // Assert
        result.EpisodeResult.Should().Be(SubmitResultState.None);
        result.PlayableId.Should().BeNull();
        result.CatalogueSearchSource.Should().BeNull();
        // It.IsAny<Podcast>() matches a null podcast too, so this still proves Categorise is never called.
        _mocker.GetMock<IUrlCategoriser>().Verify(c => c.Categorise(
                It.IsAny<Podcast>(), It.IsAny<IReadOnlyList<Episode>>(), It.IsAny<Uri>(), It.IsAny<IndexingContext>(),
                It.IsAny<bool>(), It.IsAny<NonPodcastServiceItemMetaData?>(), It.IsAny<bool>()),
            Times.Never);
        _mocker.GetMock<IPodcastProcessor>().Verify(
            p => p.AddEpisodeToExistingPodcast(It.IsAny<CategorisedItem>()), Times.Never);
        _mocker.GetMock<INewsReportRepository>().Verify(r => r.Save(It.IsAny<NewsReport>()), Times.Never);
        _mocker.GetMock<ITvShowEpisodeRepository>().Verify(r => r.Save(It.IsAny<TvShowEpisode>()), Times.Never);
    }

    [Fact(DisplayName =
        "With enrich-only set, a URL the processor matches to a stored report still enriches and saves that report and returns its id, because enrich-only blocks only creation, not adding links to the discovered item.")]
    public async Task parent_submitter_enrich_only_still_enriches_matched_report()
    {
        // Arrange
        var organisation = AddOrganisation();
        var stored = StoreReport(organisation, YouTubeUrl());
        var spotifyUrl = new Uri($"https://open.spotify.com/episode/{_fixture.CreateSpotifyId()}");
        var merged = CatalogueParentKnownEpisodes.ToEpisode(stored, new Podcast { Id = organisation.Id });
        merged.Services![ServiceKeys.Spotify] = new ServiceLink { Url = spotifyUrl };
        ProcessorReturns(new SubmitResult(SubmitResultState.Enriched, SubmitResultState.None, Episode: merged));
        var sut = _mocker.CreateInstance<CatalogueParentSubmitter>();

        // Act
        var result = await sut.Submit(CatalogueParentMatch.For(organisation), spotifyUrl, new IndexingContext(),
            new SubmitOptions(null, true, EnrichOnly: true));

        // Assert
        result.EpisodeResult.Should().Be(SubmitResultState.Enriched);
        result.PlayableId.Should().Be(stored.Id);
        result.CatalogueSearchSource!.Episode.Id.Should().Be(stored.Id);
        _reports.Should().ContainSingle();
        _savedReports.Should().ContainSingle().Which.Should().BeSameAs(stored);
        stored.Services![ServiceKeys.Spotify].Url.Should().Be(spotifyUrl);
    }

    [Fact(DisplayName =
        "The parent submitter matches the URL against the parent's stored playables (projected with ids from their service urls), like a podcast's episodes, so the categoriser and processor can find an existing item.")]
    public async Task parent_submitter_passes_stored_playables_as_known_episodes()
    {
        // Arrange
        var organisation = AddOrganisation();
        var videoId = _fixture.CreateYouTubeId();
        var stored = StoreReport(organisation, new Uri($"https://www.youtube.com/watch?v={videoId}"));
        AddOrganisation();
        var (sut, _, url) = ArrangeSubmitter();

        // Act
        await sut.Submit(CatalogueParentMatch.For(organisation), url, new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        _mocker.GetMock<IUrlCategoriser>().Verify(c => c.Categorise(
                It.IsAny<Podcast>(),
                It.Is<IReadOnlyList<Episode>>(known => known.Count == 1 && known[0].Id == stored.Id &&
                                                       known[0].Ids!.YouTube == videoId &&
                                                       known[0].Guests!.SequenceEqual(stored.Guests!)),
                url, It.IsAny<IndexingContext>(), true, It.IsAny<NonPodcastServiceItemMetaData?>(), It.IsAny<bool>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "A cross-platform resubmit the processor matches to a stored report and enriches copies the new service and subjects onto that report, saves it, re-indexes it and returns Enriched with its id, never a second report.")]
    public async Task parent_submitter_enriches_matched_report()
    {
        // Arrange
        var organisation = AddOrganisation();
        var stored = StoreReport(organisation, YouTubeUrl());
        var spotifyUrl = new Uri($"https://open.spotify.com/episode/{_fixture.CreateSpotifyId()}");
        var subject = _fixture.CreateTitle(1);
        var merged = CatalogueParentKnownEpisodes.ToEpisode(stored, new Podcast { Id = organisation.Id });
        merged.Services![ServiceKeys.Spotify] = new ServiceLink { Url = spotifyUrl };
        merged.Subjects = [subject];
        ProcessorReturns(new SubmitResult(SubmitResultState.Enriched, SubmitResultState.None, Episode: merged));
        var sut = _mocker.CreateInstance<CatalogueParentSubmitter>();

        // Act
        var result = await sut.Submit(CatalogueParentMatch.For(organisation), spotifyUrl, new IndexingContext(),
            new SubmitOptions(null, true));

        // Assert
        result.EpisodeResult.Should().Be(SubmitResultState.Enriched);
        result.PlayableId.Should().Be(stored.Id);
        result.CatalogueSearchSource!.Episode.Id.Should().Be(stored.Id);
        _reports.Should().ContainSingle();
        _savedReports.Should().ContainSingle().Which.Should().BeSameAs(stored);
        stored.Services![ServiceKeys.Spotify].Url.Should().Be(spotifyUrl);
        stored.Services.Should().ContainKey(ServiceKeys.YouTube);
        stored.Subjects.Should().Equal(subject);
    }

    [Fact(DisplayName =
        "An enriching resubmit onto a stored report that has a YouTube url but no compact YouTubeId sets YouTubeId from that url when it saves, because search reads the compact id and a url-only report shows no YouTube icon.")]
    public async Task parent_submitter_enrichment_syncs_compact_youtube_id()
    {
        // Arrange
        var organisation = AddOrganisation();
        var videoId = _fixture.CreateYouTubeId();
        var stored = StoreReport(organisation, new Uri($"https://www.youtube.com/watch?v={videoId}"));
        stored.YouTubeId = null;
        var spotifyUrl = new Uri($"https://open.spotify.com/episode/{_fixture.CreateSpotifyId()}");
        var merged = CatalogueParentKnownEpisodes.ToEpisode(stored, new Podcast { Id = organisation.Id });
        merged.Services![ServiceKeys.Spotify] = new ServiceLink { Url = spotifyUrl };
        ProcessorReturns(new SubmitResult(SubmitResultState.Enriched, SubmitResultState.None, Episode: merged));
        var sut = _mocker.CreateInstance<CatalogueParentSubmitter>();

        // Act
        var result = await sut.Submit(CatalogueParentMatch.For(organisation), spotifyUrl, new IndexingContext(),
            new SubmitOptions(null, true));

        // Assert
        result.EpisodeResult.Should().Be(SubmitResultState.Enriched);
        _savedReports.Should().ContainSingle().Which.YouTubeId.Should().Be(videoId);
    }

    [Fact(DisplayName =
        "A resubmit the processor matches to a stored report with nothing new is EpisodeAlreadyExists with that report's id, and nothing is saved or indexed.")]
    public async Task parent_submitter_known_item_already_exists()
    {
        // Arrange
        var organisation = AddOrganisation();
        var url = YouTubeUrl();
        var stored = StoreReport(organisation, url);
        var matched = CatalogueParentKnownEpisodes.ToEpisode(stored, new Podcast { Id = organisation.Id });
        ProcessorReturns(new SubmitResult(SubmitResultState.EpisodeAlreadyExists, SubmitResultState.None, Episode: matched));
        var sut = _mocker.CreateInstance<CatalogueParentSubmitter>();

        // Act
        var result = await sut.Submit(CatalogueParentMatch.For(organisation), url, new IndexingContext(),
            new SubmitOptions(null, true));

        // Assert
        result.EpisodeResult.Should().Be(SubmitResultState.EpisodeAlreadyExists);
        result.PlayableId.Should().Be(stored.Id);
        result.CatalogueSearchSource.Should().BeNull();
        _savedReports.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "The same video under another URL form (youtu.be vs watch?v=) is EpisodeAlreadyExists even when the processor would create it, because the stored report's YouTube id matches.")]
    public async Task parent_submitter_same_video_other_url_form()
    {
        // Arrange
        var organisation = AddOrganisation();
        var videoId = _fixture.CreateYouTubeId();
        var stored = StoreReport(organisation, new Uri($"https://www.youtube.com/watch?v={videoId}"));
        var (sut, _, url) = ArrangeSubmitter(new Uri($"https://youtu.be/{videoId}"));

        // Act
        var result = await sut.Submit(CatalogueParentMatch.For(organisation), url, new IndexingContext(),
            new SubmitOptions(null, true));

        // Assert
        result.EpisodeResult.Should().Be(SubmitResultState.EpisodeAlreadyExists);
        result.PlayableId.Should().Be(stored.Id);
        _savedReports.Should().BeEmpty();
        _reports.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "An explicit parent target files the URL under that news organisation by id with no podcast lookup or owner routing, and never creates a podcast.")]
    public async Task explicit_parent_target_routes_by_id()
    {
        // Arrange
        var organisation = AddOrganisation();
        var url = YouTubeUrl();
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        await sut.Submit(url, new IndexingContext(), new SubmitOptions(null, true,
            Parent: new CatalogueParentTarget(CatalogueParentKind.NewsOrganisation, organisation.Id, organisation.Name)));

        // Assert
        VerifyRoutedTo(organisation.Id, Times.Once());
        VerifyNoPodcastPipeline();
        _mocker.GetMock<IPodcastService>().Verify(
            s => s.GetEpisodeUrlOwner(It.IsAny<Uri>(), It.IsAny<IndexingContext>()), Times.Never);
        _mocker.GetMock<IPodcastRepository>().Verify(r => r.GetPodcast(It.IsAny<Guid>()), Times.Never);
    }

    [Fact(DisplayName =
        "An explicit parent target whose id is not a row of that kind (missing, or a TV show sent as a news organisation) is parent-not-found and nothing is stored.")]
    public async Task explicit_parent_target_missing_is_not_found()
    {
        // Arrange
        var show = AddShow();
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        var wrongKind = () => sut.Submit(YouTubeUrl(), new IndexingContext(), new SubmitOptions(null, true,
            Parent: new CatalogueParentTarget(CatalogueParentKind.NewsOrganisation, show.Id)));
        var missing = () => sut.Submit(YouTubeUrl(), new IndexingContext(), new SubmitOptions(null, true,
            Parent: new CatalogueParentTarget(CatalogueParentKind.TvShow, _fixture.CreateGuid())));

        // Assert
        (await wrongKind.Should().ThrowAsync<SubmitParentNotFoundException>()).Which.ParentId.Should().Be(show.Id);
        await missing.Should().ThrowAsync<SubmitParentNotFoundException>();
        VerifyRoutedTo(show.Id, Times.Never());
        VerifyNoPodcastPipeline();
    }

    [Fact(DisplayName =
        "When the channel / show owner of a URL with no podcast match cannot be resolved, the submit fails closed instead of creating a podcast, because a news organisation or TV show might own the channel.")]
    public async Task owner_lookup_failure_fails_closed()
    {
        // Arrange
        var url = YouTubeUrl();
        _mocker.GetMock<IPodcastService>()
            .Setup(s => s.GetEpisodeUrlOwner(url, It.IsAny<IndexingContext>()))
            .ThrowsAsync(new HttpRequestException("synthetic quota failure"));
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        var create = () => sut.Submit(url, new IndexingContext(), new SubmitOptions(null, true, CreatePodcast: true));
        var byUnknownName = () => sut.Submit(url, new IndexingContext(),
            new SubmitOptions(null, true, PodcastName: _fixture.CreateTitle()));

        // Assert
        await create.Should().ThrowAsync<InvalidOperationException>();
        await byUnknownName.Should().ThrowAsync<InvalidOperationException>();
        VerifyNoPodcastPipeline();
    }

    [Theory(DisplayName =
        "The parent submitter appends a created report from this week to the hero list only when the parent is flagged " +
        "always-promote-as-hero and the report is not ignored, because the flag must behave as it does for a podcast submit.")]
    [InlineData(true, false, 1, true)]
    [InlineData(true, false, 20, false)]
    [InlineData(true, true, 1, false)]
    [InlineData(null, false, 1, false)]
    [InlineData(false, false, 1, false)]
    public async Task parent_submitter_promotes_hero_when_flagged(
        bool? alwaysPromote, bool ignored, int daysAgo, bool expectPromoted)
    {
        // Arrange
        var organisation = AddOrganisation(i =>
        {
            i.YouTubeChannelId = _fixture.CreateYouTubeChannelId();
            i.AlwaysPromoteAsHero = alwaysPromote;
        });
        var url = YouTubeUrl();
        var episode = _fixture.CreateEpisode(e =>
        {
            e.ReleaseUtc = DomainTestFixture.UtcDaysAgo(daysAgo);
            e.Ignored = ignored;
            e.Services = new Dictionary<string, ServiceLink> { [ServiceKeys.YouTube] = new() { Url = url } };
        });
        ProcessorReturns(new SubmitResult(SubmitResultState.Created, SubmitResultState.None, Episode: episode));
        var sut = _mocker.CreateInstance<CatalogueParentSubmitter>();

        // Act
        await sut.Submit(CatalogueParentMatch.For(organisation), url, new IndexingContext(),
            new SubmitOptions(null, true));

        // Assert
        _reports.Should().ContainSingle();
        _mocker.GetMock<IHeroEpisodePromoter>().Verify(
            x => x.PromoteAsync(
                It.Is<IReadOnlyList<Guid>>(ids => ids.SequenceEqual(new[] { episode.Id })),
                It.IsAny<CancellationToken>()),
            expectPromoted ? Times.Once() : Times.Never());
    }

    [Theory(DisplayName =
        "The parent submitter measures the hero week window with the injected TimeProvider: a report released a day " +
        "before that clock is promoted and one released twenty days before it is not, whatever the wall clock says.")]
    [InlineData(1, true)]
    [InlineData(20, false)]
    public async Task parent_submitter_hero_window_uses_time_provider(int daysBeforeClock, bool expectPromoted)
    {
        // Arrange
        const int clockDaysAgo = 60;
        _mocker.Use<TimeProvider>(new FixedTimeProvider(DomainTestFixture.UtcDaysAgo(clockDaysAgo)));
        var organisation = AddOrganisation(i =>
        {
            i.YouTubeChannelId = _fixture.CreateYouTubeChannelId();
            i.AlwaysPromoteAsHero = true;
        });
        var url = YouTubeUrl();
        var episode = _fixture.CreateEpisode(e =>
        {
            e.ReleaseUtc = DomainTestFixture.UtcDaysAgo(clockDaysAgo + daysBeforeClock);
            e.Services = new Dictionary<string, ServiceLink> { [ServiceKeys.YouTube] = new() { Url = url } };
        });
        ProcessorReturns(new SubmitResult(SubmitResultState.Created, SubmitResultState.None, Episode: episode));
        var sut = _mocker.CreateInstance<CatalogueParentSubmitter>();

        // Act
        await sut.Submit(CatalogueParentMatch.For(organisation), url, new IndexingContext(),
            new SubmitOptions(null, true));

        // Assert
        _reports.Should().ContainSingle();
        _mocker.GetMock<IHeroEpisodePromoter>().Verify(
            x => x.PromoteAsync(
                It.Is<IReadOnlyList<Guid>>(ids => ids.SequenceEqual(new[] { episode.Id })),
                It.IsAny<CancellationToken>()),
            expectPromoted ? Times.Once() : Times.Never());
    }

    [Fact(DisplayName =
        "The parent submitter does not promote a hero on a dry run, because nothing was stored.")]
    public async Task parent_submitter_dry_run_does_not_promote_hero()
    {
        // Arrange
        var organisation = AddOrganisation(i => i.AlwaysPromoteAsHero = true);
        var url = YouTubeUrl();
        var episode = _fixture.CreateEpisode(e =>
        {
            e.ReleaseUtc = DomainTestFixture.UtcDaysAgo(1);
            e.Services = new Dictionary<string, ServiceLink> { [ServiceKeys.YouTube] = new() { Url = url } };
        });
        ProcessorReturns(new SubmitResult(SubmitResultState.Created, SubmitResultState.None, Episode: episode));
        var sut = _mocker.CreateInstance<CatalogueParentSubmitter>();

        // Act
        await sut.Submit(CatalogueParentMatch.For(organisation), url, new IndexingContext(),
            new SubmitOptions(null, true, PersistToDatabase: false));

        // Assert
        _mocker.GetMock<IHeroEpisodePromoter>().Verify(
            x => x.PromoteAsync(It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory(DisplayName =
        "The parent submitter runs a news organisation as a transient podcast with exactly its stored " +
        "bypass-short-episodes value, because the news default is saved at creation, not applied on read.")]
    [InlineData(null)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task parent_submitter_news_transient_uses_stored_bypass(bool? stored)
    {
        // Arrange
        var organisation = AddOrganisation(i =>
        {
            i.YouTubeChannelId = _fixture.CreateYouTubeChannelId();
            i.BypassShortEpisodeChecking = stored;
        });
        var (sut, _, url) = ArrangeSubmitter();

        // Act
        await sut.Submit(CatalogueParentMatch.For(organisation), url, new IndexingContext(),
            new SubmitOptions(null, true));

        // Assert
        _mocker.GetMock<IUrlCategoriser>().Verify(c => c.Categorise(
                It.Is<Podcast>(p => p.Id == organisation.Id && p.BypassShortEpisodeChecking == stored),
                It.IsAny<IReadOnlyList<Episode>>(),
                url, It.IsAny<IndexingContext>(), It.IsAny<bool>(), It.IsAny<NonPodcastServiceItemMetaData?>(),
                It.IsAny<bool>()),
            Times.Once);
        organisation.Indexing!.BypassShortEpisodeChecking.Should().Be(stored);
    }

    [Fact(DisplayName =
        "A YouTube URL on a channel a news organisation lists as an additional YouTube channel is stored under that organisation and never reaches the podcast pipeline, because an additional channel is owned exactly like the main one.")]
    public async Task additional_channel_routes_to_news_organisation()
    {
        // Arrange
        var additionalChannelId = _fixture.CreateYouTubeChannelId();
        var organisation = AddOrganisation(i =>
        {
            i.YouTubeChannelId = _fixture.CreateYouTubeChannelId();
            i.YouTubePlaylistId = _fixture.CreateYouTubePlaylistId();
        });
        organisation.AdditionalYouTubeChannels = [AdditionalYouTubeChannel.ChannelWide(additionalChannelId)];
        var url = YouTubeUrl();
        OwnerIs(url, null, new EpisodeUrlOwnerIds(YouTubeChannelId: additionalChannelId));
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        await sut.Submit(url, new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        VerifyRoutedTo(organisation.Id, Times.Once());
        VerifyNoPodcastPipeline();
        _mocker.GetMock<IYouTubePlaylistMembership>().Verify(m => m.IsVideoInPlaylist(
            It.IsAny<IYouTubeServiceWrapper>(), It.IsAny<string>(), It.IsAny<Uri>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact(DisplayName =
        "With a video URL on a news organisation's whole additional channel, a playlist-scoped TV show on that channel whose playlist holds the video wins, and otherwise the organisation keeps it, because that additional channel is claimed channel-wide and the main playlist does not scope it.")]
    public async Task additional_channel_is_channel_wide_in_playlist_tie_break()
    {
        // Arrange
        var additionalChannelId = _fixture.CreateYouTubeChannelId();
        var mainPlaylistId = _fixture.CreateYouTubePlaylistId();
        var showPlaylistId = _fixture.CreateYouTubePlaylistId();
        var organisation = AddOrganisation(i =>
        {
            i.YouTubeChannelId = _fixture.CreateYouTubeChannelId();
            i.YouTubePlaylistId = mainPlaylistId;
        });
        organisation.AdditionalYouTubeChannels = [AdditionalYouTubeChannel.ChannelWide(additionalChannelId)];
        var show = AddShow(i =>
        {
            i.YouTubeChannelId = additionalChannelId;
            i.YouTubePlaylistId = showPlaylistId;
        });
        var inShowPlaylist = YouTubeUrl();
        var outsideShowPlaylist = YouTubeUrl();
        _mocker.GetMock<IYouTubePlaylistMembership>()
            .Setup(m => m.IsVideoInPlaylist(It.IsAny<IYouTubeServiceWrapper>(), showPlaylistId, inShowPlaylist, It.IsAny<bool>()))
            .ReturnsAsync(true);
        _mocker.GetMock<IYouTubePlaylistMembership>()
            .Setup(m => m.IsVideoInPlaylist(It.IsAny<IYouTubeServiceWrapper>(), showPlaylistId, outsideShowPlaylist, It.IsAny<bool>()))
            .ReturnsAsync(false);
        var sut = _mocker.Get<ICatalogueParentLookup>();

        // Act
        var inShow = await sut.FindByOwner(
            new EpisodeUrlOwnerIds(YouTubeChannelId: additionalChannelId), inShowPlaylist, new IndexingContext());
        var outsideShow = await sut.FindByOwner(
            new EpisodeUrlOwnerIds(YouTubeChannelId: additionalChannelId), outsideShowPlaylist, new IndexingContext());

        // Assert
        inShow!.Parent.Id.Should().Be(show.Id);
        outsideShow!.Parent.Id.Should().Be(organisation.Id);
        _mocker.GetMock<IYouTubePlaylistMembership>().Verify(m => m.IsVideoInPlaylist(
            It.IsAny<IYouTubeServiceWrapper>(), mainPlaylistId, It.IsAny<Uri>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact(DisplayName =
        "A news organisation with only additional YouTube channels is not unclaimed, so a URL from another channel whose title is its name is not routed to it by title.")]
    public async Task organisation_with_additional_channels_is_not_matched_by_title()
    {
        // Arrange
        var name = "Synthetic Outlet " + _fixture.CreateTitle();
        var organisation = AddOrganisation(name: name);
        organisation.AdditionalYouTubeChannels =
            [AdditionalYouTubeChannel.ChannelWide(_fixture.CreateYouTubeChannelId())];
        var url = YouTubeUrl();
        OwnerIs(url, null,
            new EpisodeUrlOwnerIds(YouTubeChannelId: _fixture.CreateYouTubeChannelId(), YouTubeChannelTitle: name));
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        await sut.Submit(url, new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        VerifyRoutedTo(organisation.Id, Times.Never());
    }

    [Fact(DisplayName =
        "With a video URL on a news organisation's additional channel that the organisation scopes to its own playlist, the organisation wins when that playlist holds the video and a channel-wide TV show on the channel keeps any other video; without a URL the channel-wide show wins, because the additional channel's playlist scopes the organisation there and the main playlist never does (#1370).")]
    public async Task playlist_scoped_additional_channel_in_tie_break()
    {
        // Arrange
        var additionalChannelId = _fixture.CreateYouTubeChannelId();
        var mainPlaylistId = _fixture.CreateYouTubePlaylistId();
        var additionalPlaylistId = _fixture.CreateYouTubePlaylistId();
        var organisation = AddOrganisation(i =>
        {
            i.YouTubeChannelId = _fixture.CreateYouTubeChannelId();
            i.YouTubePlaylistId = mainPlaylistId;
        });
        organisation.AdditionalYouTubeChannels =
            [AdditionalYouTubeChannel.ForPlaylist(additionalChannelId, additionalPlaylistId)];
        var show = AddShow(i => i.YouTubeChannelId = additionalChannelId);
        var inPlaylist = YouTubeUrl();
        var outsidePlaylist = YouTubeUrl();
        _mocker.GetMock<IYouTubePlaylistMembership>()
            .Setup(m => m.IsVideoInPlaylist(It.IsAny<IYouTubeServiceWrapper>(), additionalPlaylistId, inPlaylist, It.IsAny<bool>()))
            .ReturnsAsync(true);
        _mocker.GetMock<IYouTubePlaylistMembership>()
            .Setup(m => m.IsVideoInPlaylist(It.IsAny<IYouTubeServiceWrapper>(), additionalPlaylistId, outsidePlaylist, It.IsAny<bool>()))
            .ReturnsAsync(false);
        var sut = _mocker.Get<ICatalogueParentLookup>();
        var ids = new EpisodeUrlOwnerIds(YouTubeChannelId: additionalChannelId);

        // Act
        var inside = await sut.FindByOwner(ids, inPlaylist, new IndexingContext());
        var outside = await sut.FindByOwner(ids, outsidePlaylist, new IndexingContext());
        var withoutUrl = await sut.FindByOwner(ids);

        // Assert
        inside!.Parent.Id.Should().Be(organisation.Id);
        outside!.Parent.Id.Should().Be(show.Id);
        withoutUrl!.Parent.Id.Should().Be(show.Id);
        _mocker.GetMock<IYouTubePlaylistMembership>().Verify(m => m.IsVideoInPlaylist(
            It.IsAny<IYouTubeServiceWrapper>(), mainPlaylistId, It.IsAny<Uri>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact(DisplayName =
        "When the organisation's playlist on its additional channel cannot be checked and a channel-wide TV show shares the channel, the parent lookup fails closed, because routing must not guess which parent owns the video (#1370).")]
    public async Task unknown_additional_playlist_membership_fails_closed_in_tie_break()
    {
        // Arrange
        var additionalChannelId = _fixture.CreateYouTubeChannelId();
        var additionalPlaylistId = _fixture.CreateYouTubePlaylistId();
        var organisation = AddOrganisation(i =>
        {
            i.YouTubeChannelId = _fixture.CreateYouTubeChannelId();
        });
        organisation.AdditionalYouTubeChannels =
            [AdditionalYouTubeChannel.ForPlaylist(additionalChannelId, additionalPlaylistId)];
        AddShow(i => i.YouTubeChannelId = additionalChannelId);
        var url = YouTubeUrl();
        _mocker.GetMock<IYouTubePlaylistMembership>()
            .Setup(m => m.IsVideoInPlaylist(It.IsAny<IYouTubeServiceWrapper>(), additionalPlaylistId, url, It.IsAny<bool>()))
            .ReturnsAsync((bool?) null);
        var sut = _mocker.Get<ICatalogueParentLookup>();

        // Act
        var act = () => sut.FindByOwner(
            new EpisodeUrlOwnerIds(YouTubeChannelId: additionalChannelId), url, new IndexingContext());

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Could not check*");
    }

    [Theory(DisplayName =
        "The parent submitter saves a NewsReport carrying the show's id, name, and owning organisation (with " +
        "ParentRemoved combining show and organisation removal), and sets CatalogueSearchSource.SeriesName to the " +
        "owning organisation's name so immediate search matches the pull indexer (#1644).")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task parent_submitter_saves_news_show_report_with_org_series_name_and_removal(bool organisationRemoved)
    {
        // Arrange
        var organisation = AddOrganisation(i => i.YouTubeChannelId = _fixture.CreateYouTubeChannelId());
        organisation.Removed = organisationRemoved;
        var show = AddNewsShow(organisation, i => i.YouTubeChannelId = _fixture.CreateYouTubeChannelId());
        show.SearchTerms = _fixture.Create<string>();
        var (sut, episode, url) = ArrangeSubmitter();

        // Act
        var result = await sut.Submit(
            CatalogueParentMatch.For(show, organisationRemoved),
            url,
            new IndexingContext(),
            new SubmitOptions(null, true));

        // Assert
        result.EpisodeResult.Should().Be(SubmitResultState.Created);
        result.ContentKind.Should().Be(SubmitClassification.NewsReport);
        result.PlayableId.Should().Be(episode.Id);
        result.CatalogueSearchSource!.Kind.Should().Be(CatalogueParentKind.NewsShow);
        result.CatalogueSearchSource.SeriesName.Should().Be(organisation.Name);
        result.CatalogueSearchSource.Parent.Id.Should().Be(show.Id);
        var saved = _reports.Should().ContainSingle().Subject;
        saved.NewsOrganisationId.Should().Be(organisation.Id);
        saved.NewsOrganisationName.Should().Be(organisation.Name);
        saved.NewsShowId.Should().Be(show.Id);
        saved.NewsShowName.Should().Be(show.Name);
        saved.PublisherSearchTerms.Should().Be(show.SearchTerms);
        saved.ParentRemoved.Should().Be(organisationRemoved);
    }

    [Fact(DisplayName =
        "The parent submitter under a news show loads only that show's reports (not the organisation desk's or " +
        "another show's), so a desk report never hides a show submit and a matching show report enriches cleanly (#1644).")]
    public async Task parent_submitter_news_show_scopes_known_playables_to_that_show()
    {
        // Arrange
        var organisation = AddOrganisation();
        var show = AddNewsShow(organisation);
        var otherShow = AddNewsShow(organisation);
        var deskUrl = YouTubeUrl();
        StoreReport(organisation, deskUrl);
        var otherShowReport = StoreReport(organisation, YouTubeUrl());
        otherShowReport.SetNewsShowProperties(otherShow);
        var showReport = StoreReport(organisation, YouTubeUrl());
        showReport.SetNewsShowProperties(show);
        var spotifyUrl = new Uri($"https://open.spotify.com/episode/{_fixture.CreateSpotifyId()}");
        var merged = CatalogueParentKnownEpisodes.ToEpisode(showReport, new Podcast { Id = show.Id });
        merged.Services![ServiceKeys.Spotify] = new ServiceLink { Url = spotifyUrl };
        ProcessorReturns(new SubmitResult(SubmitResultState.Enriched, SubmitResultState.None, Episode: merged));
        var sut = _mocker.CreateInstance<CatalogueParentSubmitter>();

        // Act
        var result = await sut.Submit(
            CatalogueParentMatch.For(show),
            spotifyUrl,
            new IndexingContext(),
            new SubmitOptions(null, true));

        // Assert
        result.EpisodeResult.Should().Be(SubmitResultState.Enriched);
        result.PlayableId.Should().Be(showReport.Id);
        result.CatalogueSearchSource!.SeriesName.Should().Be(organisation.Name);
        _mocker.GetMock<IUrlCategoriser>().Verify(c => c.Categorise(
                It.Is<Podcast>(p => p.Id == show.Id),
                It.Is<IReadOnlyList<Episode>>(known => known.Count == 1 && known[0].Id == showReport.Id),
                spotifyUrl, It.IsAny<IndexingContext>(), true, It.IsAny<NonPodcastServiceItemMetaData?>(),
                It.IsAny<bool>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "When discovery targets an existing news report under a news show (TargetNewsReportId), the parent submitter " +
        "resolves the report under the show's NewsOrganisationId, attaches the link, and uses the owning organisation's " +
        "name as CatalogueSearchSource.SeriesName (#1644).")]
    public async Task parent_submitter_news_show_attaches_to_targeted_report_and_uses_org_series_name()
    {
        // Arrange
        var organisation = AddOrganisation();
        var show = AddNewsShow(organisation);
        var existing = StoreReport(organisation, YouTubeUrl());
        existing.SetNewsShowProperties(show);
        var spotifyUrl = new Uri($"https://open.spotify.com/episode/{_fixture.CreateSpotifyId()}");
        var episode = _fixture.CreateEpisode(e =>
        {
            e.Services = new Dictionary<string, ServiceLink> { [ServiceKeys.Spotify] = new() { Url = spotifyUrl } };
        });
        _mocker.GetMock<IUrlCategoriser>()
            .Setup(c => c.Categorise(
                It.IsAny<Podcast>(), It.IsAny<IReadOnlyList<Episode>>(), spotifyUrl, It.IsAny<IndexingContext>(),
                It.IsAny<bool>(), It.IsAny<NonPodcastServiceItemMetaData?>(), It.IsAny<bool>()))
            .ReturnsAsync(new CategorisedItem(
                null, null, null,
                new CategorisedSpotifyItem(
                    _fixture.CreateSpotifyId(), _fixture.CreateSpotifyId(), show.Name, _fixture.Create<string>(),
                    organisation.Name, _fixture.CreateTitle(), _fixture.Create<string>(),
                    DomainTestFixture.UtcDaysAgo(1), _fixture.CreateDuration(), spotifyUrl, false, null),
                null, null, null, Service.Spotify));
        var sut = _mocker.CreateInstance<CatalogueParentSubmitter>();

        // Act
        var result = await sut.Submit(
            CatalogueParentMatch.For(show),
            spotifyUrl,
            new IndexingContext(),
            new SubmitOptions(null, true, TargetNewsReportId: existing.Id));

        // Assert
        result.EpisodeResult.Should().Be(SubmitResultState.Enriched);
        result.PlayableId.Should().Be(existing.Id);
        result.CatalogueSearchSource!.Kind.Should().Be(CatalogueParentKind.NewsShow);
        result.CatalogueSearchSource.SeriesName.Should().Be(organisation.Name);
        existing.Services![ServiceKeys.Spotify].Url.Should().Be(spotifyUrl);
        _savedReports.Should().ContainSingle().Which.Id.Should().Be(existing.Id);
    }

    private static async IAsyncEnumerable<T> ToAsync<T>(IEnumerable<T> items)
    {
        foreach (var item in items.ToList())
        {
            yield return item;
            await Task.Yield();
        }
    }

    // --- Plan and commit (#1211 S4 / #1681) ---

    [Fact(DisplayName =
        "With today's options (plan-only off), a URL filed under a news organisation still saves the new report " +
        "and returns no plan, because splitting submit into plan and commit must not change writes.")]
    public async Task parent_submitter_immediate_create_returns_no_plan()
    {
        // Arrange
        var organisation = AddOrganisation();
        var (sut, episode, url) = ArrangeSubmitter();

        // Act
        var result = await sut.Submit(CatalogueParentMatch.For(organisation), url, new IndexingContext(),
            new SubmitOptions(null, true));

        // Assert
        result.Plan.Should().BeNull();
        _savedReports.Should().ContainSingle().Which.Id.Should().Be(episode.Id);
    }

    [Fact(DisplayName =
        "With plan-only on, a URL filed under a news organisation saves nothing and promotes no hero, and returns " +
        "the report save a commit would make, so a staged submit can preview it.")]
    public async Task parent_submitter_plan_only_create_writes_nothing()
    {
        // Arrange
        var organisation = AddOrganisation(i => i.AlwaysPromoteAsHero = true);
        var (sut, episode, url) = ArrangeSubmitter();

        // Act
        var result = await sut.Submit(CatalogueParentMatch.For(organisation), url, new IndexingContext(),
            new SubmitOptions(null, true) with { PlanOnly = true });

        // Assert
        _savedReports.Should().BeEmpty();
        _mocker.GetMock<IHeroEpisodePromoter>().VerifyNoOtherCalls();
        result.EpisodeResult.Should().Be(SubmitResultState.Created);
        result.Plan!.Writes.Should().ContainSingle().Which.Should().BeOfType<SubmitPlanSavePlayable>()
            .Which.Playable.Should().BeOfType<NewsReport>()
            .Which.Id.Should().Be(episode.Id);
    }

    [Fact(DisplayName =
        "With plan-only on, a resubmit that enriches a stored report saves nothing and returns that report's save " +
        "as the plan, so the stored report is unchanged until the plan is committed.")]
    public async Task parent_submitter_plan_only_enrich_writes_nothing()
    {
        // Arrange
        var organisation = AddOrganisation();
        var url = YouTubeUrl();
        var stored = StoreReport(organisation, url);
        var matched = CatalogueParentKnownEpisodes.ToEpisode(stored, new Podcast { Id = organisation.Id });
        matched.Description = _fixture.Create<string>();
        ProcessorReturns(new SubmitResult(SubmitResultState.Enriched, SubmitResultState.None, Episode: matched));
        var sut = _mocker.CreateInstance<CatalogueParentSubmitter>();

        // Act
        var result = await sut.Submit(CatalogueParentMatch.For(organisation), url, new IndexingContext(),
            new SubmitOptions(null, true) with { PlanOnly = true });

        // Assert
        _savedReports.Should().BeEmpty();
        result.EpisodeResult.Should().Be(SubmitResultState.Enriched);
        result.Plan!.Writes.Should().ContainSingle().Which.Should().BeOfType<SubmitPlanSavePlayable>()
            .Which.Playable.Id.Should().Be(stored.Id);
    }


    [Fact(DisplayName =
        "A resubmit that enriches a stored news report keeps its year-only release (#2024).")]
    public async Task parent_submitter_keeps_a_year_only_release()
    {
        // Arrange
        var organisation = AddOrganisation();
        var stored = StoreReport(organisation, YouTubeUrl());
        var year = DomainTestFixture.UtcDateDaysAgo(3650).Year;
        stored.SetRelease(CatalogueRelease.FromYear(year));
        var spotifyUrl = new Uri($"https://open.spotify.com/episode/{_fixture.CreateSpotifyId()}");
        var merged = CatalogueParentKnownEpisodes.ToEpisode(stored, new Podcast { Id = organisation.Id });
        merged.Services![ServiceKeys.Spotify] = new ServiceLink { Url = spotifyUrl };
        merged.ReleaseUtc = DomainTestFixture.UtcDateDaysAgo(5).AddHours(9);
        ProcessorReturns(new SubmitResult(SubmitResultState.Enriched, SubmitResultState.None, Episode: merged));
        var sut = _mocker.CreateInstance<CatalogueParentSubmitter>();

        // Act
        await sut.Submit(CatalogueParentMatch.For(organisation), spotifyUrl, new IndexingContext(),
            new SubmitOptions(null, true));

        // Assert
        stored.Release!.Precision.Should().Be(CatalogueReleasePrecision.Year);
        stored.Release.Year.Should().Be(year);
    }
}
