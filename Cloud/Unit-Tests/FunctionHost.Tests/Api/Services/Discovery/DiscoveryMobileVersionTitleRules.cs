using Api.Services.Discovery;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Discovery.Services;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using Xunit;

namespace FunctionHost.Tests.Api.Services.Discovery;

/// <summary>
/// Policy (Jon, 18 Dec 2026, #1892): a discovery result whose title carries the 📱 mobile-version indicator is hidden
/// from the curator's discovery list, whether or not hidden results are requested. Nothing is written.
/// </summary>
public class DiscoveryMobileVersionTitleRules
{
    private const string Phone = "\U0001F4F1";
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    private async Task<IReadOnlyList<string?>> ListedTitles(bool includeHidden, params string[] titles)
    {
        var results = titles.Select(t => new DiscoveryResult { Id = _fixture.CreateGuid(), EpisodeName = t }).ToList();
        var document = new DiscoveryResultsDocument(DateTime.UtcNow, results) { SearchSince = "1.00:00:00" };
        _mocker.GetMock<IDiscoveryResultsRepository>().Setup(r => r.GetAllUnprocessed())
            .Returns(Items([document]));
        _mocker.GetMock<IDiscoveryResultsRepository>().Setup(r => r.GetAllPendingSupervisor())
            .Returns(Items(Array.Empty<DiscoveryResultsDocument>()));
        _mocker.GetMock<IDiscoveryResultDeduplicator>()
            .Setup(d => d.Deduplicate(It.IsAny<IEnumerable<DiscoveryResult>>()))
            // Order-sensitive stand-in for the real deduplicator: of results that are the same release (same title once
            // the 📱 is ignored) the first one seen wins. Moving the 📱 filter after it would drop the plain twin.
            .Returns((IEnumerable<DiscoveryResult> r) => r
                .GroupBy(x => MobileVersionTitle.PlainTitle(x.EpisodeName), StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList());
        var sut = _mocker.CreateInstance<DiscoveryResultsService>();

        var data = await sut.Get(includeHidden, CancellationToken.None);

        _mocker.GetMock<IDiscoveryResultsRepository>().Verify(r => r.Save(It.IsAny<DiscoveryResultsDocument>()), Times.Never);
        return data.Results.Select(x => x.EpisodeName).ToList();
    }

    [Theory(DisplayName =
        "The curator discovery list hides a result whose title carries the 📱 indicator (trailing, leading or mid-title), with or without hidden results requested, and keeps a 📱-free title.")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task mobile_titled_results_are_hidden_from_the_list(bool includeHidden)
    {
        // Arrange

        // Act
        var listed = await ListedTitles(includeHidden,
            $"Trailing {Phone}", $"{Phone} Leading", $"Mid {Phone} title", "A plain title");

        // Assert
        listed.Should().Equal("A plain title");
    }

    [Fact(DisplayName =
        "The plain-titled twin of a 📱 discovery result stays in the curator list.")]
    public async Task plain_twin_stays_listed()
    {
        // Arrange

        // Act
        var listed = await ListedTitles(false, $"The Right Wing War on Christmas {Phone}", "The Right Wing War on Christmas");

        // Assert
        listed.Should().Equal("The Right Wing War on Christmas");
    }

    private static async IAsyncEnumerable<T> Items<T>(IEnumerable<T> items)
    {
        foreach (var item in items)
        {
            yield return item;
            await Task.Yield();
        }
    }
}
