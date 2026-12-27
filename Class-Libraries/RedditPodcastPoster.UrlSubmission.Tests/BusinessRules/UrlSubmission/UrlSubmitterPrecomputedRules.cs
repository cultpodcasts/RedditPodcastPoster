using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Processors;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.UrlSubmission.Submitters;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>
/// #1697: the submitter reuses a staged submit's owner route and categorisation only when every input still matches, and
/// otherwise routes and categorises as an unpaired submit does. Each rule drives the real <see cref="UrlSubmitter"/>.
/// </summary>
public class UrlSubmitterPrecomputedRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly Podcast _podcast;
    private readonly Uri _url;
    private readonly IndexingContext _context = new();
    private readonly Episode _episode;
    private readonly CategorisedItem _categorised;
    private readonly EpisodeUrlRoute _route;

    public UrlSubmitterPrecomputedRules()
    {
        _podcast = _fixture.CreatePodcast();
        _episode = _fixture.CreateStoredEpisode(_podcast);
        _url = new Uri($"https://www.itv.com/watch/{_fixture.CreateYouTubeId()}");
        _categorised = new CategorisedItem(_podcast, [_episode], _episode, null, null, null, null, Service.Other);
        _route = new EpisodeUrlRoute(new EpisodeUrlOwner(_podcast, EpisodeUrlOwnerIds.None), _podcast, null);

        _mocker.GetMock<IEpisodeUrlRouter>()
            .Setup(x => x.RouteByOwner(It.IsAny<Uri>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync(_route);
        _mocker.GetMock<IUrlCategoriser>()
            .Setup(c => c.Categorise(
                It.IsAny<Podcast?>(), It.IsAny<Uri>(), It.IsAny<IndexingContext>(),
                It.IsAny<bool>(), It.IsAny<NonPodcastServiceItemMetaData?>(), It.IsAny<bool>()))
            .ReturnsAsync(_categorised);
        _mocker.GetMock<ICategorisedItemProcessor>()
            .Setup(p => p.ProcessCategorisedItem(It.IsAny<CategorisedItem>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(new SubmitResult(
                SubmitResultState.EpisodeAlreadyExists,
                SubmitResultState.None,
                Episode: _episode,
                Podcast: _podcast));
        _mocker.GetMock<IPodcastRepository>()
            .Setup(x => x.GetPodcast(It.IsAny<Guid>()))
            .ReturnsAsync(_podcast);
    }

    private SubmitPrecomputed Pair(Uri? url = null, IndexingContext? context = null, bool matchOther = true) =>
        new(url ?? _url, context ?? _context, matchOther, null, false, _route, _categorised);

    [Fact(DisplayName =
        "an owner-routed submit with a matching precomputed pair reuses its owner route and categorisation: it does not route or categorise again")]
    public async Task matching_pair_is_reused_without_routing_or_categorising_again()
    {
        // Arrange
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        await sut.Submit(_url, _context, new SubmitOptions(null, MatchOtherServices: true, Precomputed: Pair()));

        // Assert
        _mocker.GetMock<IEpisodeUrlRouter>().Verify(
            x => x.RouteByOwner(It.IsAny<Uri>(), It.IsAny<IndexingContext>()), Times.Never);
        _mocker.GetMock<IUrlCategoriser>().Verify(c => c.Categorise(
            It.IsAny<Podcast?>(), It.IsAny<Uri>(), It.IsAny<IndexingContext>(),
            It.IsAny<bool>(), It.IsAny<NonPodcastServiceItemMetaData?>(), It.IsAny<bool>()), Times.Never);
        _mocker.GetMock<ICategorisedItemProcessor>().Verify(
            p => p.ProcessCategorisedItem(_categorised, It.IsAny<SubmitOptions>()), Times.Once);
    }

    [Fact(DisplayName =
        "a precomputed pair for a different URL is not reused: the owner-routed submit routes and categorises the URL it was given")]
    public async Task pair_for_a_different_url_is_not_reused()
    {
        // Arrange
        var sut = _mocker.CreateInstance<UrlSubmitter>();
        var other = new Uri($"https://www.itv.com/watch/{_fixture.CreateYouTubeId()}");

        // Act
        await sut.Submit(_url, _context, new SubmitOptions(null, MatchOtherServices: true, Precomputed: Pair(url: other)));

        // Assert
        _mocker.GetMock<IEpisodeUrlRouter>().Verify(
            x => x.RouteByOwner(_url, _context), Times.Once);
        _mocker.GetMock<IUrlCategoriser>().Verify(c => c.Categorise(
            It.IsAny<Podcast?>(), _url, It.IsAny<IndexingContext>(),
            It.IsAny<bool>(), It.IsAny<NonPodcastServiceItemMetaData?>(), It.IsAny<bool>()), Times.Once);
    }

    [Fact(DisplayName =
        "a precomputed pair made with different categorisation options is not reused: the submit categorises with its own options")]
    public async Task pair_with_different_categorisation_options_is_not_reused()
    {
        // Arrange
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        await sut.Submit(_url, _context, new SubmitOptions(null, MatchOtherServices: true, Precomputed: Pair(matchOther: false)));

        // Assert
        _mocker.GetMock<IEpisodeUrlRouter>().Verify(
            x => x.RouteByOwner(_url, _context), Times.Once);
    }

    [Fact(DisplayName =
        "a submit with an explicit podcast id never uses an owner route, precomputed or not, and attaches to the named podcast")]
    public async Task explicit_podcast_id_ignores_the_precomputed_owner_route()
    {
        // Arrange
        var sut = _mocker.CreateInstance<UrlSubmitter>();
        var podcastId = _podcast.Id;

        // Act
        await sut.Submit(_url, _context, new SubmitOptions(podcastId, MatchOtherServices: true, Precomputed: Pair()));

        // Assert
        _mocker.GetMock<IEpisodeUrlRouter>().Verify(
            x => x.RouteByOwner(It.IsAny<Uri>(), It.IsAny<IndexingContext>()), Times.Never);
        _mocker.GetMock<IPodcastRepository>().Verify(x => x.GetPodcast(podcastId), Times.Once);
    }

    [Fact(DisplayName =
        "an owner-routed submit with no precomputed pair routes and categorises the URL itself, as it did before staging reused a route")]
    public async Task no_precomputed_pair_routes_and_categorises_the_url()
    {
        // Arrange
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        await sut.Submit(_url, _context, new SubmitOptions(null, MatchOtherServices: true));

        // Assert
        _mocker.GetMock<IEpisodeUrlRouter>().Verify(
            x => x.RouteByOwner(_url, _context), Times.Once);
        _mocker.GetMock<IUrlCategoriser>().Verify(c => c.Categorise(
            It.IsAny<Podcast?>(), _url, It.IsAny<IndexingContext>(),
            It.IsAny<bool>(), It.IsAny<NonPodcastServiceItemMetaData?>(), It.IsAny<bool>()), Times.Once);
    }
}
