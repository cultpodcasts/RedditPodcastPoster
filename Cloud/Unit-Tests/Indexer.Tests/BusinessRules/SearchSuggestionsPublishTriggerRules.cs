using FluentAssertions;
using Indexer.Triggers;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.ContentPublisher.ApiCache;
using RedditPodcastPoster.ContentPublisher.Publishers;
using Xunit;

namespace Indexer.Tests.BusinessRules;

public class SearchSuggestionsPublishTriggerRules
{
    private readonly AutoMocker _mocker = new();

    public SearchSuggestionsPublishTriggerRules()
    {
        _mocker.Use<IApiCachePurgeCommandBuilder>(new ApiCachePurgeCommandBuilder());
        _mocker.GetMock<ILogger<SearchSuggestionsPublishTrigger>>()
            .Setup(x => x.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
    }

    private Task Run() =>
        _mocker.CreateInstance<SearchSuggestionsPublishTrigger>().Run(new TimerInfo(), CancellationToken.None);

    private void VerifyPurgeLogged(Times times) =>
        _mocker.GetMock<ILogger<SearchSuggestionsPublishTrigger>>().Verify(x => x.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) =>
                    (state == null ? string.Empty : state.ToString() ?? string.Empty).Contains(
                        "cf cache purge -z cultpodcasts.com --body '{\\\"files\\\":[\\\"https://api.cultpodcasts.com/search-suggestions\\\"") &&
                    (state == null ? string.Empty : state.ToString() ?? string.Empty).Contains("X-Search-Suggestions-Cache") &&
                    (state == null ? string.Empty : state.ToString() ?? string.Empty).Contains("does not clear browser caches")),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            times);

    [Fact(DisplayName =
        "When the weekly publish succeeds, then the search-suggestions purge command is logged at Information (no purge is performed), so it is visible in App Insights.")]
    public async Task Success_LogsPurgeCommand()
    {
        // Arrange

        // Act
        await Run();

        // Assert
        VerifyPurgeLogged(Times.Once());
    }

    [Theory(DisplayName =
        "The weekly timer publishes the TV show watch links, even when the search-suggestions publish then fails, because it is their backstop (RPP #1895).")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Timer_PublishesTvShowLinks(bool suggestionsFail)
    {
        // Arrange
        if (suggestionsFail)
        {
            _mocker.GetMock<ISearchSuggestionsPublisher>()
                .Setup(x => x.PublishSearchSuggestions(It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("synthetic failure"));
        }

        // Act
        await Record.ExceptionAsync(Run);

        // Assert
        _mocker.GetMock<ITvShowLinksPublisher>()
            .Verify(x => x.PublishTvShowLinks(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "When the weekly publish throws, then the failure propagates and no purge command is logged.")]
    public async Task Failure_NoPurgeCommand()
    {
        // Arrange
        _mocker.GetMock<ISearchSuggestionsPublisher>()
            .Setup(x => x.PublishSearchSuggestions(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("synthetic failure"));

        // Act
        var act = Run;

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
        VerifyPurgeLogged(Times.Never());
    }
}
