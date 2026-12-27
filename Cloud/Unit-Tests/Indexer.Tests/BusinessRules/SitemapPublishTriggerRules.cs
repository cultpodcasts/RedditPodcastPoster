using System.Reflection;
using FluentAssertions;
using Indexer.Triggers;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.ContentPublisher.Publishers;
using Xunit;

namespace Indexer.Tests.BusinessRules;

public class SitemapPublishTriggerRules
{
    private readonly AutoMocker _mocker = new();

    public SitemapPublishTriggerRules()
    {
        _mocker.GetMock<ILogger<SitemapPublishTrigger>>().Setup(x => x.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
    }

    [Fact(DisplayName =
        "The sitemap timer is registered on the NCRONTAB expression '0 37 7 * * 0' (Sunday 07:37 UTC, 30 minutes after the 07:07 search-suggestions timer).")]
    public void TimerExpressionPinned()
    {
        // Arrange
        var run = typeof(SitemapPublishTrigger).GetMethod(nameof(SitemapPublishTrigger.Run))!;
        var timer = run.GetParameters().Select(p => p.GetCustomAttribute<TimerTriggerAttribute>()).Single(a => a != null)!;
        var suggestions = typeof(SearchSuggestionsPublishTrigger).GetMethod(nameof(SearchSuggestionsPublishTrigger.Run))!
            .GetParameters().Select(p => p.GetCustomAttribute<TimerTriggerAttribute>()).Single(a => a != null)!;

        // Act

        // Assert
        timer.Schedule.Should().Be("0 37 7 * * 0");
        suggestions.Schedule.Should().Be("0 7 7 * * 0");
        run.GetCustomAttribute<FunctionAttribute>()!.Name.Should().Be("SitemapPublish");
    }

    [Fact(DisplayName = "When the weekly sitemap publish throws, the failure propagates so the timer run is recorded as failed.")]
    public async Task FailurePropagates()
    {
        // Arrange
        _mocker.GetMock<ISitemapPublisher>()
            .Setup(x => x.PublishSitemap(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("synthetic failure"));

        // Act
        var act = () => _mocker.CreateInstance<SitemapPublishTrigger>().Run(new TimerInfo(), CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact(DisplayName = "When the weekly timer fires, the sitemap is published once.")]
    public async Task PublishesOnce()
    {
        // Arrange

        // Act
        await _mocker.CreateInstance<SitemapPublishTrigger>().Run(new TimerInfo(), CancellationToken.None);

        // Assert
        _mocker.GetMock<ISitemapPublisher>().Verify(x => x.PublishSitemap(It.IsAny<CancellationToken>()), Times.Once);
    }
}
