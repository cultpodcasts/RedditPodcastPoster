using System.Net;
using AutoFixture;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Discovery.Repositories;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Discovery;
using Xunit;

namespace Discovery.Tests.BusinessRules.DiscoveryReviewOverdue;

public class DiscoveryResultsOverdueMarkerRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private DiscoveryResultsDocument? _stored;
    private DiscoveryResultsDocument? _replaced;
    private ItemRequestOptions? _replaceOptions;
    private QueryDefinition? _query;
    private bool _precondition;

    public DiscoveryResultsOverdueMarkerRules()
    {
        var response = _mocker.GetMock<ItemResponse<DiscoveryResultsDocument>>();
        response.SetupGet(r => r.Resource).Returns(() => _stored!);
        response.SetupGet(r => r.ETag).Returns("etag");
        var container = _mocker.GetMock<Container>();
        container
            .Setup(c => c.ReadItemAsync<DiscoveryResultsDocument>(It.IsAny<string>(), It.IsAny<PartitionKey>(),
                It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => response.Object);
        var feed = _mocker.GetMock<FeedIterator<string>>();
        feed.SetupGet(f => f.HasMoreResults).Returns(false);
        container
            .Setup(c => c.GetItemQueryIterator<string>(It.IsAny<QueryDefinition>(), It.IsAny<string>(),
                It.IsAny<QueryRequestOptions>()))
            .Returns((QueryDefinition q, string _, QueryRequestOptions _) =>
            {
                _query = q;
                return feed.Object;
            });
        container
            .Setup(c => c.ReplaceItemAsync(It.IsAny<DiscoveryResultsDocument>(), It.IsAny<string>(),
                It.IsAny<PartitionKey?>(), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .Returns((DiscoveryResultsDocument d, string _, PartitionKey? _, ItemRequestOptions o, CancellationToken _) =>
            {
                if (_precondition)
                {
                    throw new CosmosException("changed", HttpStatusCode.PreconditionFailed, 0, "", 0);
                }

                _replaced = d;
                _replaceOptions = o;
                return Task.FromResult(response.Object);
            });
    }

    private DiscoveryResultsRepository Sut() => _mocker.CreateInstance<DiscoveryResultsRepository>();

    private DiscoveryResultsDocument Stored(DiscoveryResultsDocumentState state, DateTime? alertedAt = null) =>
        _stored = new DiscoveryResultsDocument(DomainTestFixture.UtcDaysAgo(1), [])
        {
            SearchSince = _fixture.Create<string>(),
            State = state,
            OverdueAlertedAt = alertedAt
        };

    [Fact(DisplayName =
        "Releasing a held report back to Unprocessed clears its overdue marker, because the overdue clock restarts and it may alert again.")]
    public async Task release_resets_marker()
    {
        // Arrange
        var document = Stored(DiscoveryResultsDocumentState.PendingSupervisor, DomainTestFixture.UtcDaysAgo(1));

        // Act
        var moved = await Sut().TryTransitionState(document.Id, DiscoveryResultsDocumentState.PendingSupervisor,
            DiscoveryResultsDocumentState.Unprocessed);

        // Assert
        moved.Should().BeTrue();
        _replaced!.State.Should().Be(DiscoveryResultsDocumentState.Unprocessed);
        _replaced.OverdueAlertedAt.Should().BeNull();
        _replaceOptions!.IfMatchEtag.Should().Be("etag");
    }

    [Fact(DisplayName =
        "Claiming an overdue alert writes overdueAlertedAt as a UTC date-time on an Unprocessed report, because the marker follows the UTC date-time rules.")]
    public async Task claim_writes_utc_marker()
    {
        // Arrange
        var document = Stored(DiscoveryResultsDocumentState.Unprocessed);
        var at = DateTime.SpecifyKind(DomainTestFixture.UtcToday.AddHours(3), DateTimeKind.Unspecified);

        // Act
        var claimed = await Sut().TryMarkOverdueAlerted(document.Id, at);

        // Assert
        claimed.Should().BeTrue();
        _replaced!.OverdueAlertedAt.Should().Be(at);
        _replaced.OverdueAlertedAt!.Value.Kind.Should().Be(DateTimeKind.Utc);
        _replaceOptions!.IfMatchEtag.Should().Be("etag");
    }

    [Theory(DisplayName =
        "A claim is refused for a report that is no longer Unprocessed or already carries the marker, because there is one alert per stuck report.")]
    [InlineData(DiscoveryResultsDocumentState.PendingSupervisor, false)]
    [InlineData(DiscoveryResultsDocumentState.Processed, false)]
    [InlineData(DiscoveryResultsDocumentState.Unprocessed, true)]
    public async Task claim_refused_when_not_claimable(DiscoveryResultsDocumentState state, bool alreadyMarked)
    {
        // Arrange
        var document = Stored(state, alreadyMarked ? DomainTestFixture.UtcDaysAgo(1) : null);

        // Act
        var claimed = await Sut().TryMarkOverdueAlerted(document.Id, DomainTestFixture.UtcToday);

        // Assert
        claimed.Should().BeFalse();
        _replaced.Should().BeNull();
    }

    [Fact(DisplayName =
        "A claim that loses the ETag race (412) returns false and sends nothing, because exactly one writer wins.")]
    public async Task claim_loses_etag_race()
    {
        // Arrange
        var document = Stored(DiscoveryResultsDocumentState.Unprocessed);
        _precondition = true;

        // Act
        var claimed = await Sut().TryMarkOverdueAlerted(document.Id, DomainTestFixture.UtcToday);

        // Assert
        claimed.Should().BeFalse();
    }

    [Fact(DisplayName =
        "The overdue candidate query selects only Unprocessed Discovery reports with no marker, and bounds _ts by unix SECONDS (before = now - OverdueAfter, after = now - MaxAge), because a seconds/milliseconds mix-up or swapped bounds would alert nothing or everything.")]
    public async Task candidate_query_uses_unix_second_bounds()
    {
        // Arrange
        var before = DomainTestFixture.UtcToday.AddHours(-1);
        var after = DomainTestFixture.UtcToday.AddHours(-13);

        // Act
        var ids = await Sut().GetOverdueUnprocessedIds(before, after);

        // Assert
        ids.Should().BeEmpty();
        var query = _query!;
        query.QueryText.Should().Contain("SELECT VALUE c.id")
            .And.Contain("c.state = @state")
            .And.Contain("NOT IS_DEFINED(c.overdueAlertedAt)")
            .And.Contain("c._ts <= @before")
            .And.Contain("c._ts >= @after");
        var parameters = query.GetQueryParameters().ToDictionary(p => p.Name, p => p.Value);
        parameters["@state"].Should().Be("Unprocessed");
        parameters["@type"].Should().Be("Discovery");
        parameters["@before"].Should().Be(new DateTimeOffset(before, TimeSpan.Zero).ToUnixTimeSeconds());
        parameters["@after"].Should().Be(new DateTimeOffset(after, TimeSpan.Zero).ToUnixTimeSeconds());
        ((long) parameters["@before"]).Should().BeGreaterThan((long) parameters["@after"]);
    }
}
