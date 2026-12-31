using System.Net;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.Abstractions.Streaming;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Processors;
using RedditPodcastPoster.UrlSubmission.Services;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

public class WbdSiblingLinkRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<TvShowEpisode> _episodes = [];
    private readonly TvShow _show;
    private readonly Uri _maxUrl;
    private readonly WbdSiblingLink _sibling;

    public WbdSiblingLinkRules()
    {
        var path = $"show/{_fixture.CreateGuid()}/s1/e2-{_fixture.CreateYouTubeId()}/{_fixture.CreateGuid()}";
        _maxUrl = new Uri($"https://www.hbomax.com/{path}");
        _sibling = new WbdSiblingLink(
            StreamingServiceWire.ToKey(StreamingService.DiscoveryPlus),
            new Uri($"https://www.discoveryplus.com/{path}"));
        _show = new TvShow(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        _mocker.Use<TimeProvider>(TimeProvider.System);
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(x => x.GetByTvShowId(_show.Id))
            .Returns(() => _episodes.ToList().ToAsyncEnumerable());
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(x => x.Save(It.IsAny<TvShowEpisode>()))
            .Callback<TvShowEpisode>(episode =>
            {
                _episodes.RemoveAll(x => x.Id == episode.Id);
                _episodes.Add(episode);
            })
            .Returns(Task.CompletedTask);
        _mocker.GetMock<IUrlCategoriser>()
            .Setup(x => x.Categorise(
                It.IsAny<Podcast>(), It.IsAny<IReadOnlyList<Episode>>(), It.IsAny<Uri>(), It.IsAny<IndexingContext>(),
                It.IsAny<bool>(), It.IsAny<NonPodcastServiceItemMetaData?>(), It.IsAny<bool>()))
            .ReturnsAsync(() => new CategorisedItem(null, null, null, null, null, null,
                new ResolvedNonPodcastServiceItem(StreamingService.HboMax, Url: _maxUrl, Title: _fixture.CreateTitle()),
                Service.Other));
    }

    private void SiblingPage(bool exists) =>
        _mocker.GetMock<IWbdSiblingLinkResolver>()
            .Setup(x => x.Find(StreamingService.HboMax, _maxUrl))
            .ReturnsAsync(exists ? _sibling : null);

    private Episode SubmittedEpisode() => _fixture.CreateEpisode(e =>
        e.Services = new Dictionary<string, ServiceLink>
        {
            [StreamingServiceWire.ToKey(StreamingService.HboMax)] = new() { Url = _maxUrl }
        });

    private Task<SubmitResult> SubmitUnderShow(SubmitResult processed)
    {
        _mocker.GetMock<IPodcastProcessor>()
            .Setup(x => x.AddEpisodeToExistingPodcast(It.IsAny<CategorisedItem>()))
            .ReturnsAsync(processed);
        return _mocker.CreateInstance<CatalogueParentSubmitter>().Submit(
            CatalogueParentMatch.For(_show), _maxUrl, new IndexingContext(), new SubmitOptions(null, true));
    }

    [Theory(DisplayName =
        "A new TV episode filed under a chosen TV show from an HBO Max URL holds the Discovery+ link " +
        "exactly when the Discovery+ page exists, as a submit without a chosen show does.")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task new_episode_under_show_holds_sibling_only_when_page_exists(bool exists)
    {
        // Arrange
        SiblingPage(exists);
        var episode = SubmittedEpisode();

        // Act
        await SubmitUnderShow(new SubmitResult(SubmitResultState.Created, SubmitResultState.None, Episode: episode));

        // Assert
        _episodes.Should().ContainSingle().Which.Services!.ContainsKey(_sibling.ServiceKey).Should().Be(exists);
    }

    [Fact(DisplayName =
        "Resubmitting an HBO Max URL under a TV show adds the missing Discovery+ link to the stored episode " +
        "when that page exists, even though nothing else changed.")]
    public async Task resubmit_adds_missing_sibling()
    {
        // Arrange
        SiblingPage(true);
        var matched = SubmittedEpisode();
        var stored = new TvShowEpisode(matched.Title)
        {
            Id = matched.Id,
            TvShowId = _show.Id,
            Services = ServiceLinkMap.CloneWithoutNulls(matched.Services)
        };
        _episodes.Add(stored);

        // Act
        var result = await SubmitUnderShow(new SubmitResult(
            SubmitResultState.EpisodeAlreadyExists, SubmitResultState.None, Episode: matched));

        // Assert
        result.EpisodeResult.Should().Be(SubmitResultState.Enriched);
        _mocker.GetMock<ITvShowEpisodeRepository>().Verify(
            x => x.Save(It.Is<TvShowEpisode>(saved =>
                saved.Id == stored.Id && saved.Services![_sibling.ServiceKey].Url == _sibling.Url)),
            Times.Once);
        result.CatalogueSearchSource!.Episode.Services![_sibling.ServiceKey].Url.Should().Be(_sibling.Url);
    }

    [Fact(DisplayName =
        "Resubmitting an HBO Max URL for a stored episode that already holds a different Discovery+ link keeps " +
        "that link, does not check the sibling page and saves nothing.")]
    public async Task resubmit_keeps_the_stored_sibling()
    {
        // Arrange
        var held = new Uri($"https://www.discoveryplus.com/video/{_fixture.CreateGuid()}");
        var matched = SubmittedEpisode();
        matched.Services![_sibling.ServiceKey] = new ServiceLink { Url = held };
        var stored = new TvShowEpisode(matched.Title)
        {
            Id = matched.Id,
            TvShowId = _show.Id,
            Services = ServiceLinkMap.CloneWithoutNulls(matched.Services)
        };
        _episodes.Add(stored);

        // Act
        var result = await SubmitUnderShow(new SubmitResult(
            SubmitResultState.EpisodeAlreadyExists, SubmitResultState.None, Episode: matched));

        // Assert
        result.EpisodeResult.Should().Be(SubmitResultState.EpisodeAlreadyExists);
        stored.Services![_sibling.ServiceKey].Url.Should().Be(held);
        _mocker.GetMock<IWbdSiblingLinkResolver>().Verify(
            x => x.Find(It.IsAny<StreamingService>(), It.IsAny<Uri>()), Times.Never);
        _mocker.GetMock<ITvShowEpisodeRepository>().Verify(x => x.Save(It.IsAny<TvShowEpisode>()), Times.Never);
    }

    [Theory(DisplayName =
        "A Discovery+ / HBO Max sibling link is offered only when its page answers successfully at the same " +
        "catalogue id; a not-found page or a redirect elsewhere offers nothing.")]
    [InlineData(HttpStatusCode.OK, false, true)]
    [InlineData(HttpStatusCode.NotFound, false, false)]
    [InlineData(HttpStatusCode.OK, true, false)]
    public async Task sibling_offered_only_when_page_exists(HttpStatusCode status, bool redirected, bool offered)
    {
        // Arrange
        UsePage(request =>
        {
            var finalUrl = redirected ? new Uri(request.RequestUri!, "/") : request.RequestUri;
            return new HttpResponseMessage(status)
            {
                RequestMessage = new HttpRequestMessage(HttpMethod.Get, finalUrl)
            };
        });

        // Act
        var found = await _mocker.CreateInstance<WbdSiblingLinkResolver>().Find(StreamingService.HboMax, _maxUrl);

        // Assert
        found.Should().Be(offered ? _sibling : null);
    }

    [Fact(DisplayName =
        "The catalogue id a sibling page must keep is the last id in the path, not the last path segment.")]
    public async Task sibling_catalogue_id_is_the_last_id_in_the_path()
    {
        // Arrange
        var showId = _fixture.CreateGuid();
        var url = new Uri($"https://www.hbomax.com/show/{showId}/s1");
        UsePage(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            RequestMessage = new HttpRequestMessage(
                HttpMethod.Get, new Uri($"https://www.discoveryplus.com/show/{showId}"))
        });

        // Act
        var found = await _mocker.CreateInstance<WbdSiblingLinkResolver>().Find(StreamingService.HboMax, url);

        // Assert
        found!.Url.Should().Be(new Uri($"https://www.discoveryplus.com/show/{showId}/s1"));
    }

    [Theory(DisplayName =
        "A sibling page that cannot be checked, or does not answer in time, offers no link and does not fail the submit.")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task sibling_check_failure_offers_nothing(bool timedOut)
    {
        // Arrange
        UsePage(_ => throw (timedOut
            ? new TaskCanceledException()
            : new HttpRequestException(_fixture.CreateTitle())));

        // Act
        var found = await _mocker.CreateInstance<WbdSiblingLinkResolver>().Find(StreamingService.HboMax, _maxUrl);

        // Assert
        found.Should().BeNull();
    }

    private void UsePage(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
        _mocker.GetMock<IHttpClientFactory>()
            .Setup(x => x.CreateClient(nameof(WbdSiblingLinkResolver)))
            .Returns(() => new HttpClient(new StubHandler(respond)));

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => Task.FromResult(respond(request));
    }
}
