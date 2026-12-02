using System.Linq.Expressions;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.UrlSubmission.Submitters;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>
/// Discovery submits (curator submit and supervisor apply) follow the toolbar's catalogue ownership rule: a discovery
/// result whose YouTube / Spotify / Apple URL a film, film trailer, TV episode or news report already stores is not
/// re-created as a podcast episode (#1089). All ids, names and URLs are synthetic.
/// </summary>
public class CatalogueOwnedDiscoveryUrlSubmitterRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    [Fact(DisplayName =
        "When a discovery result's youtu.be link is a video a film holds as a trailer, the result is already-exists for that film and the discovery submitter is not called, because the trailer's episode row was deleted on attach and must not come back.")]
    public async Task discovery_result_with_a_film_trailer_url_creates_nothing()
    {
        // Arrange
        var videoId = _fixture.CreateYouTubeId();
        var film = new Film(_fixture.CreateTitle())
        {
            Trailers =
            [
                new FilmTrailer
                {
                    Id = _fixture.CreateGuid(),
                    Title = _fixture.CreateTitle(),
                    Url = new Uri($"https://www.youtube.com/watch?v={videoId}")
                }
            ]
        };
        _mocker.GetMock<IFilmRepository>()
            .Setup(x => x.GetBy(It.IsAny<Expression<Func<Film, bool>>>()))
            .ReturnsAsync((Expression<Func<Film, bool>> predicate) => predicate.Compile()(film) ? film : null);
        _mocker.Use(Options.Create(new SubmitContentTypesOptions()));
        _mocker.Use<IUrlMembershipLookup>(_mocker.CreateInstance<UrlMembershipLookup>());
        var sut = CreateSut();

        // Act
        var result = await sut.Submit(
            Result(youTube: new Uri($"https://youtu.be/{videoId}")),
            new IndexingContext(),
            new SubmitOptions(null, true));

        // Assert
        result.State.Should().Be(DiscoverySubmitResultState.EpisodeAlreadyExists);
        result.ContentKind.Should().Be(SubmitClassification.Film);
        result.PlayableId.Should().Be(film.Id);
        result.Episode.Should().BeNull();
        VerifyInnerNotCalled();
        _mocker.GetMock<IEpisodeUrlRouter>().Verify(
            x => x.RouteByOwner(It.IsAny<Uri>(), It.IsAny<IndexingContext>()), Times.Never);
    }

    [Fact(DisplayName =
        "When only one of a discovery result's URLs (Spotify) is film-owned, the whole result is already-exists, because discovery matched the URLs as one item.")]
    public async Task one_film_owned_url_stops_the_whole_result()
    {
        // Arrange
        var spotify = SpotifyUrl();
        var youTube = YouTubeUrl();
        var filmId = _fixture.CreateGuid();
        SetupOwner(spotify, new CatalogueServiceUrlOwner(SubmitClassification.Film, null, filmId));
        SetupOwner(youTube, null);
        var sut = CreateSut();

        // Act
        var result = await sut.Submit(Result(youTube, spotify), new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        result.State.Should().Be(DiscoverySubmitResultState.EpisodeAlreadyExists);
        result.PlayableId.Should().Be(filmId);
        VerifyInnerNotCalled();
    }

    [Theory(DisplayName =
        "When a TV episode or news report owns a discovery result's YouTube URL and routing finds no parent for it, the result is already-exists for that item instead of becoming a podcast episode.")]
    [InlineData(SubmitClassification.TvShowEpisode)]
    [InlineData(SubmitClassification.NewsReport)]
    public async Task tv_or_news_owned_url_with_no_routed_parent_stops(string contentKind)
    {
        // Arrange
        var url = YouTubeUrl();
        var playableId = _fixture.CreateGuid();
        var parentId = _fixture.CreateGuid();
        SetupOwner(url, new CatalogueServiceUrlOwner(contentKind, _fixture.CreateTitle(), playableId, parentId));
        Route(url, null);
        var sut = CreateSut();

        // Act
        var result = await sut.Submit(Result(url), new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        result.State.Should().Be(DiscoverySubmitResultState.EpisodeAlreadyExists);
        result.ContentKind.Should().Be(contentKind);
        result.PlayableId.Should().Be(playableId);
        result.ParentId.Should().Be(parentId);
        VerifyInnerNotCalled();
    }

    [Fact(DisplayName =
        "When a TV episode of one show owns a discovery result's URL and routing finds a different show, the result is already-exists, because submitting under the routed show would create a second TV episode.")]
    public async Task tv_owned_url_routed_to_a_different_show_stops()
    {
        // Arrange
        var url = YouTubeUrl();
        var owningShow = new TvShow(_fixture.CreateTitle());
        SetupOwner(url, new CatalogueServiceUrlOwner(
            SubmitClassification.TvShowEpisode, owningShow.Name, _fixture.CreateGuid(), owningShow.Id));
        Route(url, CatalogueParentMatch.For(new TvShow(_fixture.CreateTitle())));
        var sut = CreateSut();

        // Act
        var result = await sut.Submit(Result(url), new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        result.State.Should().Be(DiscoverySubmitResultState.EpisodeAlreadyExists);
        VerifyInnerNotCalled();
    }

    [Fact(DisplayName =
        "When a TV episode owns a discovery result's URL and routing finds its own show, the discovery submitter runs as before, because the parent submitter matches and enriches the stored episode.")]
    public async Task tv_owned_url_routed_to_its_own_show_is_submitted()
    {
        // Arrange
        var url = YouTubeUrl();
        var show = new TvShow(_fixture.CreateTitle());
        SetupOwner(url, new CatalogueServiceUrlOwner(
            SubmitClassification.TvShowEpisode, show.Name, _fixture.CreateGuid(), show.Id));
        Route(url, CatalogueParentMatch.For(show));
        var discoveryResult = Result(url);
        var innerResult = new DiscoverySubmitResult(DiscoverySubmitResultState.EnrichedEpisode,
            ContentKind: SubmitClassification.TvShowEpisode);
        _mocker.GetMock<IDiscoveryUrlSubmitter>()
            .Setup(x => x.Submit(discoveryResult, It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(innerResult);
        var sut = CreateSut();

        // Act
        var result = await sut.Submit(discoveryResult, new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        result.Should().BeSameAs(innerResult);
    }

    [Fact(DisplayName =
        "When no film, TV episode or news report owns any of a discovery result's URLs, the discovery submitter runs as before and no extra routing is done.")]
    public async Task unowned_result_is_submitted_without_extra_routing()
    {
        // Arrange
        var youTube = YouTubeUrl();
        var spotify = SpotifyUrl();
        SetupOwner(youTube, null);
        SetupOwner(spotify, null);
        var discoveryResult = Result(youTube, spotify);
        var innerResult = new DiscoverySubmitResult(DiscoverySubmitResultState.CreatedEpisode);
        _mocker.GetMock<IDiscoveryUrlSubmitter>()
            .Setup(x => x.Submit(discoveryResult, It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(innerResult);
        var sut = CreateSut();

        // Act
        var result = await sut.Submit(discoveryResult, new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        result.Should().BeSameAs(innerResult);
        _mocker.GetMock<IEpisodeUrlRouter>().Verify(
            x => x.RouteByOwner(It.IsAny<Uri>(), It.IsAny<IndexingContext>()), Times.Never);
    }

    [Fact(DisplayName =
        "When the same discovery result is submitted twice in one request scope (language probe then ingest), each podcast-platform URL is ownership-looked-up once, because the scoped guard caches owners across probe and ingest.")]
    public async Task probe_then_ingest_looks_up_each_url_once()
    {
        // Arrange
        var youTube = YouTubeUrl();
        var spotify = SpotifyUrl();
        var apple = AppleUrl();
        SetupOwner(youTube, null);
        SetupOwner(spotify, null);
        SetupOwner(apple, null);
        var discoveryResult = Result(youTube, spotify, apple);
        var innerResult = new DiscoverySubmitResult(DiscoverySubmitResultState.CreatedEpisode);
        _mocker.GetMock<IDiscoveryUrlSubmitter>()
            .Setup(x => x.Submit(discoveryResult, It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(innerResult);
        var sut = CreateSut();

        // Act — probe then ingest share the same scoped guard (same SUT instance).
        await sut.Submit(discoveryResult, new IndexingContext(), new SubmitOptions(null, true));
        await sut.Submit(discoveryResult, new IndexingContext(), new SubmitOptions(null, true));

        // Assert — three URLs, one lookup each (not six).
        _mocker.GetMock<IUrlMembershipLookup>().Verify(
            x => x.FindCatalogueServiceUrlOwner(youTube, It.IsAny<CancellationToken>()), Times.Once);
        _mocker.GetMock<IUrlMembershipLookup>().Verify(
            x => x.FindCatalogueServiceUrlOwner(spotify, It.IsAny<CancellationToken>()), Times.Once);
        _mocker.GetMock<IUrlMembershipLookup>().Verify(
            x => x.FindCatalogueServiceUrlOwner(apple, It.IsAny<CancellationToken>()), Times.Once);
        _mocker.GetMock<IUrlMembershipLookup>().Verify(
            x => x.FindCatalogueServiceUrlOwner(It.IsAny<Uri>(), It.IsAny<CancellationToken>()),
            Times.Exactly(3));
    }

    [Fact(DisplayName =
        "When a film-owned discovery URL is submitted twice in one request scope (language probe then ingest), the ownership lookup runs once and both submits are already-exists, because the scoped guard caches non-null owners too.")]
    public async Task probe_then_ingest_caches_film_owned_url()
    {
        // Arrange
        var url = YouTubeUrl();
        var filmId = _fixture.CreateGuid();
        SetupOwner(url, new CatalogueServiceUrlOwner(SubmitClassification.Film, null, filmId));
        var discoveryResult = Result(url);
        var sut = CreateSut();

        // Act
        var first = await sut.Submit(discoveryResult, new IndexingContext(), new SubmitOptions(null, true));
        var second = await sut.Submit(discoveryResult, new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        first.State.Should().Be(DiscoverySubmitResultState.EpisodeAlreadyExists);
        second.State.Should().Be(DiscoverySubmitResultState.EpisodeAlreadyExists);
        first.PlayableId.Should().Be(filmId);
        second.PlayableId.Should().Be(filmId);
        _mocker.GetMock<IUrlMembershipLookup>().Verify(
            x => x.FindCatalogueServiceUrlOwner(url, It.IsAny<CancellationToken>()), Times.Once);
        VerifyInnerNotCalled();
    }

    [Fact(DisplayName =
        "When a discovery result's YouTube URL is a podcast episode's primary, the result still goes to the inner submitter, because a live episode's own YouTube is not catalogue-owned (RPP #1411).")]
    public async Task youtube_primary_on_a_podcast_episode_is_submitted_to_the_inner_submitter()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        var url = EpisodeServicePresence.TryGetUrl(episode, ServiceKeys.YouTube)!;
        var episodes = new InMemoryEpisodeRepository();
        episodes.Seed(episode);
        _mocker.Use<IEpisodeRepository>(episodes);
        _mocker.Use(Options.Create(new SubmitContentTypesOptions()));
        _mocker.Use<IUrlMembershipLookup>(_mocker.CreateInstance<UrlMembershipLookup>());
        var inner = new DiscoverySubmitResult(DiscoverySubmitResultState.CreatedEpisode);
        _mocker.GetMock<IDiscoveryUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<DiscoveryResult>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(inner);
        var sut = CreateSut();

        // Act
        var result = await sut.Submit(Result(url), new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        result.Should().BeSameAs(inner);
    }

    [Theory(DisplayName =
        "When a news show's report owns a discovery URL, explicit submitOptions.Parent targeting that NewsShow " +
        "passes the ownership guard and invokes IDiscoveryUrlSubmitter, whereas targeting the owning desk " +
        "NewsOrganisation or another show stops as already-exists (#1644).")]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task news_show_report_explicit_parent_allows_its_own_show_and_blocks_desk_or_other_show(
        bool targetOwnShow, bool targetOrganisation)
    {
        // Arrange
        var url = YouTubeUrl();
        var organisation = new NewsOrganisation(_fixture.CreateTitle());
        var show = new NewsShow(_fixture.CreateTitle())
        {
            NewsOrganisationId = organisation.Id,
            NewsOrganisationName = organisation.Name
        };
        var otherShow = new NewsShow(_fixture.CreateTitle())
        {
            NewsOrganisationId = organisation.Id,
            NewsOrganisationName = organisation.Name
        };
        var report = new NewsReport(_fixture.CreateTitle())
        {
            Id = _fixture.CreateGuid(),
            Services = new Dictionary<string, ServiceLink> { [ServiceKeys.YouTube] = new() { Url = url } }
        };
        report.SetNewsShowProperties(show);
        _mocker.GetMock<INewsReportRepository>()
            .Setup(x => x.GetBy(It.IsAny<Expression<Func<NewsReport, bool>>>()))
            .ReturnsAsync((Expression<Func<NewsReport, bool>> predicate) => predicate.Compile()(report) ? report : null);
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(r => r.GetNewsOrganisation(organisation.Id))
            .ReturnsAsync(organisation);
        _mocker.GetMock<INewsShowRepository>()
            .Setup(r => r.GetNewsShow(show.Id))
            .ReturnsAsync(show);
        _mocker.GetMock<INewsShowRepository>()
            .Setup(r => r.GetNewsShow(otherShow.Id))
            .ReturnsAsync(otherShow);
        _mocker.Use(Options.Create(new SubmitContentTypesOptions { Enabled = true }));
        _mocker.Use<IUrlMembershipLookup>(_mocker.CreateInstance<UrlMembershipLookup>());
        _mocker.Use<ICatalogueParentLookup>(_mocker.CreateInstance<CatalogueParentLookup>());

        var target = targetOwnShow
            ? new CatalogueParentTarget(CatalogueParentKind.NewsShow, show.Id, show.Name)
            : targetOrganisation
                ? new CatalogueParentTarget(CatalogueParentKind.NewsOrganisation, organisation.Id, organisation.Name)
                : new CatalogueParentTarget(CatalogueParentKind.NewsShow, otherShow.Id, otherShow.Name);
        var discoveryResult = Result(url);
        var innerResult = new DiscoverySubmitResult(DiscoverySubmitResultState.EnrichedEpisode,
            ContentKind: SubmitClassification.NewsReport, PlayableId: report.Id, ParentId: show.Id);
        _mocker.GetMock<IDiscoveryUrlSubmitter>()
            .Setup(x => x.Submit(discoveryResult, It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(innerResult);
        var sut = CreateSut();

        // Act
        var result = await sut.Submit(discoveryResult, new IndexingContext(),
            new SubmitOptions(null, true, Parent: target));

        // Assert
        if (targetOwnShow)
        {
            result.Should().BeSameAs(innerResult);
        }
        else
        {
            result.State.Should().Be(DiscoverySubmitResultState.EpisodeAlreadyExists);
            result.ContentKind.Should().Be(SubmitClassification.NewsReport);
            result.PlayableId.Should().Be(report.Id);
            result.ParentId.Should().Be(show.Id);
            VerifyInnerNotCalled();
        }
    }

        /// <summary>The decorator with the real ownership guard over the (mocked or real) membership lookup.</summary>
    private CatalogueOwnedDiscoveryUrlSubmitter CreateSut()
    {
        _mocker.Use<ICatalogueOwnershipGuard>(_mocker.CreateInstance<CatalogueOwnershipGuard>());
        return _mocker.CreateInstance<CatalogueOwnedDiscoveryUrlSubmitter>();
    }

    private Uri YouTubeUrl() => new($"https://www.youtube.com/watch?v={_fixture.CreateYouTubeId()}");

    private Uri SpotifyUrl() => new($"https://open.spotify.com/episode/{_fixture.CreateSpotifyId()}");

    private Uri AppleUrl() =>
        new($"https://podcasts.apple.com/us/podcast/episode/id{_fixture.CreateAppleId()}");

    private static DiscoveryResult Result(Uri? youTube = null, Uri? spotify = null, Uri? apple = null) =>
        new() { Urls = new DiscoveryResultUrls { YouTube = youTube, Spotify = spotify, Apple = apple } };

    private void SetupOwner(Uri url, CatalogueServiceUrlOwner? owner) =>
        _mocker.GetMock<IUrlMembershipLookup>()
            .Setup(x => x.FindCatalogueServiceUrlOwner(url, It.IsAny<CancellationToken>()))
            .ReturnsAsync(owner);

    private void Route(Uri url, CatalogueParentMatch? parent) =>
        _mocker.GetMock<IEpisodeUrlRouter>()
            .Setup(x => x.RouteByOwner(url, It.IsAny<IndexingContext>()))
            .ReturnsAsync(new EpisodeUrlRoute(null, null, parent));

    private void VerifyInnerNotCalled() =>
        _mocker.GetMock<IDiscoveryUrlSubmitter>().Verify(
            x => x.Submit(It.IsAny<DiscoveryResult>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()),
            Times.Never);
}
