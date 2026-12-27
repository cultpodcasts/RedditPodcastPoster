using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.UrlSubmission.Submitters;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

public class SubmitStepAttributionRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    [Fact(DisplayName =
        "A slow owner routing is reported as its own submit step, so the time does not show as a silent gap (#1865).")]
    public async Task slow_owner_routing_is_attributed()
    {
        // Arrange
        var logger = new RecordingLogger<UrlSubmitter>();
        _mocker.Use<ILogger<UrlSubmitter>>(logger);
        _mocker.GetMock<IEpisodeUrlRouter>()
            .Setup(x => x.RouteByOwner(It.IsAny<Uri>(), It.IsAny<IndexingContext>()))
            .Returns(async () =>
            {
                await Task.Delay(SlowStepTimerThreshold);
                throw new InvalidOperationException(_fixture.Create<string>());
            });
        var sut = _mocker.CreateInstance<UrlSubmitter>();

        // Act
        var act = () => sut.Submit(_fixture.Create<Uri>(), new IndexingContext(), new SubmitOptions(null, false));

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
        logger.Entries.Should().Contain(x => x.Message.Contains("step='owner-route'"));
    }

    private static readonly TimeSpan SlowStepTimerThreshold =
        RedditPodcastPoster.PodcastServices.Abstractions.SlowStepTimer.DefaultThreshold + TimeSpan.FromMilliseconds(100);
}
