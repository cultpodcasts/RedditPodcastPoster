using System.Net;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Social;
using RedditPodcastPoster.Persistence.Lookups;

namespace RedditPodcastPoster.Persistence.Tests;

public class XPostCuratorOrderStoreRules
{
    private readonly AutoMocker _mocker = new();

    [Fact(DisplayName =
        "When the curator order is written, then ranks follow list position from zero and the singleton is upserted, because the list is a complete statement of intent and a repeat must store the same thing.")]
    public async Task replace_assigns_rank_from_position_and_upserts()
    {
        // Arrange
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        XPostCuratorOrder? stored = null;
        _mocker.GetMock<Container>()
            .Setup(x => x.UpsertItemAsync(It.IsAny<XPostCuratorOrder>(), It.IsAny<PartitionKey?>(),
                It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .Callback((XPostCuratorOrder d, PartitionKey? _, ItemRequestOptions? _, CancellationToken _) => stored = d)
            .ReturnsAsync((ItemResponse<XPostCuratorOrder>)null!);
        var sut = _mocker.CreateInstance<XPostCuratorOrderStore>();
        var now = DomainTestFixture.UtcDaysAgo(1);

        // Act
        await sut.Replace(
        [
            new XPostCuratorOrderItem { Id = first, Kind = "Episode", Rank = 9 },
            new XPostCuratorOrderItem { Id = second, Kind = "Film", Rank = 3 }
        ], now);

        // Assert
        stored.Should().NotBeNull();
        stored!.Id.Should().Be(XPostCuratorOrder._Id);
        stored.UpdatedUtc.Should().Be(now);
        stored.Items.Select(x => (x.Id, x.Kind, x.Rank)).Should()
            .Equal((first, "Episode", 0), (second, "Film", 1));
    }

    [Fact(DisplayName =
        "When no curator order has been written, then reading returns null, because an absent order means no curator ranking rather than an error.")]
    public async Task get_returns_null_when_not_found()
    {
        // Arrange
        _mocker.GetMock<Container>()
            .Setup(x => x.ReadItemAsync<XPostCuratorOrder>(It.IsAny<string>(), It.IsAny<PartitionKey>(),
                It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new CosmosException("synthetic", HttpStatusCode.NotFound, 0, string.Empty, 0));
        var sut = _mocker.CreateInstance<XPostCuratorOrderStore>();

        // Act
        var order = await sut.Get();

        // Assert
        order.Should().BeNull();
    }

    [Fact(DisplayName =
        "When a stored order holds empty ids, negative ranks or a repeated id, then the ranks map skips the bad entries and keeps the lowest rank for a repeat, because a malformed document must never stop a posting run.")]
    public void ranks_map_tolerates_malformed_entries()
    {
        // Arrange
        var good = Guid.NewGuid();
        var repeated = Guid.NewGuid();
        var order = new XPostCuratorOrder
        {
            Items =
            [
                new XPostCuratorOrderItem { Id = Guid.Empty, Rank = 0 },
                new XPostCuratorOrderItem { Id = Guid.NewGuid(), Rank = -1 },
                new XPostCuratorOrderItem { Id = good, Rank = 2 },
                new XPostCuratorOrderItem { Id = repeated, Rank = 5 },
                new XPostCuratorOrderItem { Id = repeated, Rank = 3 }
            ]
        };

        // Act
        var ranks = XPostCuratorOrderRanks.ToRanks(order);

        // Assert
        ranks.Should().BeEquivalentTo(new Dictionary<Guid, int> { [good] = 2, [repeated] = 3 });
        XPostCuratorOrderRanks.ToRanks(null).Should().BeEmpty();
    }
}
