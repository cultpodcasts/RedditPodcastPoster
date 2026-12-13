using System.Net;
using AutoFixture;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using RedditPodcastPoster.Discovery.Repositories;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Discovery;
using Xunit;

namespace Discovery.Tests.BusinessRules.DiscoveryReviewOverdue;

public class DiscoveryResultsOverdueMarkerRules
{
    private readonly Fixture _fixture = new();
    private readonly Mock<Container> _container = new();
    private DiscoveryResultsDocument? _stored;
    private DiscoveryResultsDocument? _replaced;
    private bool _precondition;

    public DiscoveryResultsOverdueMarkerRules()
    {
        _container
            .Setup(c => c.ReadItemAsync<DiscoveryResultsDocument>(It.IsAny<string>(), It.IsAny<PartitionKey>(),
                It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                var response = new Mock<ItemResponse<DiscoveryResultsDocument>>();
                response.SetupGet(r => r.Resource).Returns(_stored!);
                response.SetupGet(r => r.ETag).Returns("etag");
                return response.Object;
            });
        _container
            .Setup(c => c.ReplaceItemAsync(It.IsAny<DiscoveryResultsDocument>(), It.IsAny<string>(),
                It.IsAny<PartitionKey?>(), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .Returns((DiscoveryResultsDocument d, string _, PartitionKey? _, ItemRequestOptions o, CancellationToken _) =>
            {
                if (_precondition)
                {
                    throw new CosmosException("changed", HttpStatusCode.PreconditionFailed, 0, "", 0);
                }

                _replaced = d;
                return Task.FromResult(new Mock<ItemResponse<DiscoveryResultsDocument>>().Object);
            });
    }

    private DiscoveryResultsRepository Sut() => new(_container.Object, NullLogger<DiscoveryResultsRepository>.Instance);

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
}
