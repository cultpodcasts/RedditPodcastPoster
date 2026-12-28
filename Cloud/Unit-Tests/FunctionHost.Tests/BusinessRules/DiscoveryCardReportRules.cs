using Api.Dtos;
using Api.Dtos.Extensions;
using Api.Services.Discovery;
using AutoFixture;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Discovery.Services;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using Xunit;

namespace FunctionHost.Tests.BusinessRules;

/// <summary>Which report each Discovery card belongs to (#2248).</summary>
public class DiscoveryCardReportRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    private DiscoveryResult Card(Uri? youTube = null) => new()
    {
        EpisodeName = _fixture.Create<string>(),
        Released = DateTime.UtcNow.AddDays(-1),
        Urls = new DiscoveryResultUrls
        {
            YouTube = youTube ?? new Uri($"https://www.youtube.com/watch?v={Guid.NewGuid():N}")
        }
    };

    private static DiscoveryResultsDocument Report(params DiscoveryResult[] results) =>
        new(DateTime.UtcNow, results) { SearchSince = "1.00:00:00" };

    private async Task<IReadOnlyList<DiscoveryResponse.Item>> Listed(params DiscoveryResultsDocument[] reports)
    {
        _mocker.Use<IDiscoveryResultDeduplicator>(new DiscoveryResultDeduplicator());
        var repository = _mocker.GetMock<IDiscoveryResultsRepository>();
        repository.Setup(x => x.GetAllUnprocessed()).Returns(reports.ToAsyncEnumerable());
        repository.Setup(x => x.GetAllPendingSupervisor())
            .Returns(Array.Empty<DiscoveryResultsDocument>().ToAsyncEnumerable());
        var data = await _mocker.CreateInstance<DiscoveryResultsService>().Get(false, CancellationToken.None);
        return data.ToDto().Results.ToList();
    }

    [Fact(DisplayName = "Each Discovery card says which report holds it (reportId).")]
    public async Task each_card_names_its_report()
    {
        // Arrange
        var first = Report(Card());
        var second = Report(Card(), Card());

        // Act
        var cards = await Listed(first, second);

        // Assert
        cards.Should().HaveCount(3);
        foreach (var report in new[] { first, second })
        {
            cards.Where(x => x.ReportId == report.Id).Select(x => x.Id)
                .Should().BeEquivalentTo(report.DiscoveryResults.Select(x => x.Id));
        }
    }

    [Theory(DisplayName =
        "When two reports hold the same release, the card names the report holding the copy that survives " +
        "deduplication.")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task deduplicated_card_names_the_surviving_copys_report(bool reversed)
    {
        // Arrange
        var url = new Uri($"https://www.youtube.com/watch?v={Guid.NewGuid():N}");
        var reports = new[] { Report(Card(url)), Report(Card(url)) };
        if (reversed)
        {
            Array.Reverse(reports);
        }

        // Act
        var cards = await Listed(reports);

        // Assert
        var card = cards.Should().ContainSingle().Subject;
        card.ReportId.Should().Be(reports.Single(x => x.DiscoveryResults.Any(y => y.Id == card.Id)).Id);
    }
}
