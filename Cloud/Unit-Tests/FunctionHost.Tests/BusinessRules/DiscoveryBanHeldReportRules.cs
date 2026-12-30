using System.Linq.Expressions;
using Api.Models;
using Api.Services.Discovery;
using Api.Services.Podcasts;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using Xunit;
using Podcast = RedditPodcastPoster.Models.Podcasts.Podcast;

namespace FunctionHost.Tests.BusinessRules;

public class DiscoveryBanHeldReportRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<DiscoveryResultsDocument> _queued = [];
    private readonly List<DiscoveryResultsDocument> _held = [];
    private readonly List<PodcastChangeRequestWrapper> _updates = [];
    private readonly string _channelId;
    private readonly Podcast _podcast;

    public DiscoveryBanHeldReportRules()
    {
        _channelId = _fixture.CreateYouTubeChannelId();
        _podcast = _fixture.CreatePodcast(p => p.YouTubeChannelId = _channelId);
        var results = _mocker.GetMock<IDiscoveryResultsRepository>();
        results.Setup(r => r.GetAllUnprocessed()).Returns(() => ToAsync(_queued));
        results.Setup(r => r.GetAllPendingSupervisor()).Returns(() => ToAsync(_held));
        results.Setup(r => r.TryUpdate(It.IsAny<Guid>(), It.IsAny<Action<DiscoveryResultsDocument>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, Action<DiscoveryResultsDocument> change, CancellationToken _) =>
            {
                change(_queued.Concat(_held).Single(x => x.Id == id));
                return true;
            });
        _mocker.GetMock<IPodcastRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<Podcast, bool>>>()))
            .Returns((Expression<Func<Podcast, bool>> predicate) =>
                ToAsync(new[] { _podcast }.Where(predicate.Compile())));
        _mocker.GetMock<IPodcastUpdateService>()
            .Setup(s => s.UpdateAsync(It.IsAny<PodcastChangeRequestWrapper>(), It.IsAny<CancellationToken>()))
            .Callback<PodcastChangeRequestWrapper, CancellationToken>((wrapper, _) => _updates.Add(wrapper))
            .ReturnsAsync(new PodcastUpdateResult(PodcastUpdateStatus.Accepted));
    }

    [Fact(DisplayName =
        "Removing a podcast from a card in a report held for a supervisor removes the podcast and marks every card of that channel, held or still queued, because the submission review page works on held reports.")]
    public async Task held_report_card_can_be_removed()
    {
        // Arrange
        var result = Result();
        var heldSibling = Result();
        var queuedSibling = Result();
        _held.Add(Document(DiscoveryResultsDocumentState.PendingSupervisor, result, heldSibling));
        _queued.Add(Document(DiscoveryResultsDocumentState.Unprocessed, queuedSibling));
        var sut = _mocker.CreateInstance<DiscoveryChannelBanService>();

        // Act
        var outcome = await sut.BanAsync(result.Id, CancellationToken.None);

        // Assert
        outcome.Status.Should().Be(DiscoveryChannelBanStatus.Accepted);
        _updates.Should().ContainSingle().Which.Podcast.Removed.Should().BeTrue();
        result.MatchingPodcastIds.Should().Equal(_podcast.Id);
        heldSibling.MatchingPodcastIds.Should().Equal(_podcast.Id);
        queuedSibling.MatchingPodcastIds.Should().Equal(_podcast.Id);
    }

    [Fact(DisplayName =
        "Removing a podcast never saves a whole report, because an apply or release can move a held report while the command is running and a stale save would undo it.")]
    public async Task report_is_not_saved_whole()
    {
        // Arrange
        var result = Result();
        _held.Add(Document(DiscoveryResultsDocumentState.PendingSupervisor, result));
        var sut = _mocker.CreateInstance<DiscoveryChannelBanService>();

        // Act
        await sut.BanAsync(result.Id, CancellationToken.None);

        // Assert
        _mocker.GetMock<IDiscoveryResultsRepository>()
            .Verify(r => r.Save(It.IsAny<DiscoveryResultsDocument>()), Times.Never);
    }

    private DiscoveryResult Result() => new() { Id = _fixture.CreateGuid(), YouTubeChannelId = _channelId };

    private DiscoveryResultsDocument Document(DiscoveryResultsDocumentState state, params DiscoveryResult[] results) =>
        new(DomainTestFixture.UtcDaysAgo(1), results) { SearchSince = _fixture.Create<string>(), State = state };

    private static async IAsyncEnumerable<T> ToAsync<T>(IEnumerable<T> items)
    {
        foreach (var item in items.ToList())
        {
            yield return item;
            await Task.Yield();
        }
    }
}
