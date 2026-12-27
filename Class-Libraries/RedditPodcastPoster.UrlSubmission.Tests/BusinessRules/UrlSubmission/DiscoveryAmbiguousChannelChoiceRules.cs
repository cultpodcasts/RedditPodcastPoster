using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Adaptors;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Processors;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.UrlSubmission.Submitters;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>
/// #1703: a discovery video on a channel shared by several playlist-scoped podcasts (none holding the video) is
/// ambiguous. The curator's answer to the hold is the podcast id on the submit options; it only settles an ambiguity.
/// All ids and URLs are synthetic.
/// </summary>
public class DiscoveryAmbiguousChannelChoiceRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly Uri _url;
    private readonly DiscoveryResult _result;
    private readonly Podcast _first;
    private readonly Podcast _second;

    public DiscoveryAmbiguousChannelChoiceRules()
    {
        _url = new Uri($"https://www.youtube.com/watch?v={_fixture.CreateYouTubeId()}");
        _result = new DiscoveryResult { Urls = new DiscoveryResultUrls { YouTube = _url } };
        _first = _fixture.CreatePodcast();
        _second = _fixture.CreatePodcast();
        _mocker.Use<ISubmitResultAdaptor>(new SubmitResultAdaptor());
        _mocker.GetMock<IPodcastRepository>().Setup(x => x.GetPodcast(_first.Id)).ReturnsAsync(_first);
        _mocker.GetMock<IPodcastRepository>().Setup(x => x.GetPodcast(_second.Id)).ReturnsAsync(_second);
        _mocker.GetMock<IEpisodeUrlRouter>()
            .Setup(x => x.RouteByOwner(_url, It.IsAny<IndexingContext>()))
            .ThrowsAsync(new AmbiguousPodcastNameException("youtube-channel:UCshared", [_first.Id, _second.Id]));
    }

    [Fact(DisplayName =
        "With no chosen podcast an ambiguous shared channel still throws AmbiguousPodcastNameException with the candidates, because the submitter never guesses an owner.")]
    public async Task without_a_choice_the_ambiguity_still_surfaces()
    {
        // Arrange
        var sut = _mocker.CreateInstance<DiscoveryUrlSubmitter>();

        // Act
        var act = () => sut.Submit(_result, new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        (await act.Should().ThrowAsync<AmbiguousPodcastNameException>())
            .Which.PodcastIds.Should().BeEquivalentTo([_first.Id, _second.Id]);
    }

    [Fact(DisplayName =
        "With the curator's chosen podcast, one of the named candidates, the video is submitted to that podcast, because the answer to a discovery identity hold must settle the ambiguity.")]
    public async Task a_chosen_candidate_keeps_the_url()
    {
        // Arrange
        _mocker.GetMock<IDiscoveryResultProcessor>()
            .Setup(x => x.CreateSubmitResult(It.IsAny<DiscoveryResult>(), It.IsAny<IndexingContext>(),
                It.IsAny<SubmitOptions>(), It.IsAny<Podcast?>(), It.IsAny<Podcast?>(), It.IsAny<Podcast?>()))
            .ReturnsAsync(new SubmitResult(SubmitResultState.None, SubmitResultState.Enriched));
        var sut = _mocker.CreateInstance<DiscoveryUrlSubmitter>();

        // Act
        await sut.Submit(_result, new IndexingContext(), new SubmitOptions(_second.Id, true));

        // Assert
        _mocker.GetMock<IDiscoveryResultProcessor>().Verify(x => x.CreateSubmitResult(
            _result, It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>(),
            null, null, It.Is<Podcast?>(p => p != null && p.Id == _second.Id)), Times.Once);
    }

    [Fact(DisplayName =
        "A chosen podcast that is not one of the candidates does not settle the ambiguity, which still throws, because a stale or forged choice must never file a video under an unrelated podcast.")]
    public async Task a_choice_outside_the_candidates_is_ignored()
    {
        // Arrange
        var sut = _mocker.CreateInstance<DiscoveryUrlSubmitter>();

        // Act
        var act = () => sut.Submit(_result, new IndexingContext(), new SubmitOptions(_fixture.CreateGuid(), true));

        // Assert
        await act.Should().ThrowAsync<AmbiguousPodcastNameException>();
        _mocker.GetMock<IDiscoveryResultProcessor>().VerifyNoOtherCalls();
    }
}
