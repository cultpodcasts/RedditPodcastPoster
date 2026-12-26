using System.Net;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Social;
using RedditPodcastPoster.Persistence.Lookups;

namespace RedditPodcastPoster.Persistence.Tests;

public class XDailyPostSpendStoreRules
{
    private readonly AutoMocker _mocker = new();

    private static DateOnly Today => DateOnly.FromDateTime(DomainTestFixture.UtcToday);

    private static CosmosException CosmosStatus(HttpStatusCode status) => new("synthetic", status, 0, string.Empty, 0);

    private void StoredDoc(XDailyPostSpend? doc, string etag = "\"e1\"")
    {
        var container = _mocker.GetMock<Container>();
        if (doc == null)
        {
            container
                .Setup(x => x.ReadItemAsync<XDailyPostSpend>(It.IsAny<string>(), It.IsAny<PartitionKey>(),
                    It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(CosmosStatus(HttpStatusCode.NotFound));
            return;
        }

        var response = new AutoMocker().GetMock<ItemResponse<XDailyPostSpend>>();
        response.SetupGet(x => x.Resource).Returns(doc);
        response.SetupGet(x => x.ETag).Returns(etag);
        container
            .Setup(x => x.ReadItemAsync<XDailyPostSpend>(It.IsAny<string>(), It.IsAny<PartitionKey>(),
                It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(response.Object);
    }

    private void VerifyReplaced(Func<XDailyPostSpend, bool> match, Times times) =>
        _mocker.GetMock<Container>().Verify(x => x.ReplaceItemAsync(
            It.Is<XDailyPostSpend>(d => match(d)),
            It.IsAny<string>(),
            It.IsAny<PartitionKey?>(),
            It.Is<ItemRequestOptions>(o => o != null && o.IfMatchEtag == "\"e1\""),
            It.IsAny<CancellationToken>()), times);

    [Theory(DisplayName =
        "Reading the day's post count writes nothing: today's count is returned, an earlier day counts as none, and a later stored day counts as full.")]
    [InlineData(0, 4)]
    [InlineData(-1, 0)]
    [InlineData(1, int.MaxValue)]
    public async Task reading_the_count_changes_nothing(int storedDayOffset, int expected)
    {
        // Arrange
        StoredDoc(new XDailyPostSpend { Day = Today.AddDays(storedDayOffset).ToString("yyyy-MM-dd"), Posts = 4 });
        var sut = _mocker.CreateInstance<XDailyPostSpendStore>();

        // Act
        var posts = await sut.GetPostsAsync(Today);

        // Assert
        posts.Should().Be(expected);
        VerifyReplaced(_ => true, Times.Never());
    }

    [Fact(DisplayName =
        "When the day already holds the cap, then the reservation is refused and nothing is written, because the daily budget is a hard stop.")]
    public async Task cap_reached_refuses_without_writing()
    {
        // Arrange
        StoredDoc(new XDailyPostSpend { Day = Today.ToString("yyyy-MM-dd"), Posts = 10 });
        var sut = _mocker.CreateInstance<XDailyPostSpendStore>();

        // Act
        var reserved = await sut.TryReserveAsync(Today, 10);

        // Assert
        reserved.Should().BeFalse();
        VerifyReplaced(_ => true, Times.Never());
    }

    [Fact(DisplayName =
        "When the day is below the cap, then the reservation increments the count with the read ETag, because a conditional write stops two concurrent runs both taking the last slot.")]
    public async Task below_cap_reserves_with_etag()
    {
        // Arrange
        StoredDoc(new XDailyPostSpend { Day = Today.ToString("yyyy-MM-dd"), Posts = 9 });
        var sut = _mocker.CreateInstance<XDailyPostSpendStore>();

        // Act
        var reserved = await sut.TryReserveAsync(Today, 10);

        // Assert
        reserved.Should().BeTrue();
        VerifyReplaced(d => d.Posts == 10, Times.Once());
    }

    [Fact(DisplayName =
        "When the stored count belongs to an earlier UTC day, then the count restarts at one for the new day, because the daily budget resets with the UTC day.")]
    public async Task new_utc_day_restarts_the_count()
    {
        // Arrange
        StoredDoc(new XDailyPostSpend { Day = Today.AddDays(-1).ToString("yyyy-MM-dd"), Posts = 10 });
        var sut = _mocker.CreateInstance<XDailyPostSpendStore>();

        // Act
        var reserved = await sut.TryReserveAsync(Today, 10);

        // Assert
        reserved.Should().BeTrue();
        VerifyReplaced(d => d.Posts == 1 && d.Day == Today.ToString("yyyy-MM-dd"), Times.Once());
    }

    [Fact(DisplayName =
        "When another run changed the count between the read and the write, then the reservation re-reads and is refused if that run took the last slot, because concurrent runs must not both overspend.")]
    public async Task etag_conflict_rereads_and_refuses_when_cap_now_reached()
    {
        // Arrange
        var day = Today.ToString("yyyy-MM-dd");
        var first = new AutoMocker().GetMock<ItemResponse<XDailyPostSpend>>();
        first.SetupGet(x => x.Resource).Returns(new XDailyPostSpend { Day = day, Posts = 9 });
        first.SetupGet(x => x.ETag).Returns("\"e1\"");
        var second = new AutoMocker().GetMock<ItemResponse<XDailyPostSpend>>();
        second.SetupGet(x => x.Resource).Returns(new XDailyPostSpend { Day = day, Posts = 10 });
        second.SetupGet(x => x.ETag).Returns("\"e2\"");
        var container = _mocker.GetMock<Container>();
        container
            .SetupSequence(x => x.ReadItemAsync<XDailyPostSpend>(It.IsAny<string>(), It.IsAny<PartitionKey>(),
                It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(first.Object)
            .ReturnsAsync(second.Object);
        container
            .Setup(x => x.ReplaceItemAsync(It.IsAny<XDailyPostSpend>(), It.IsAny<string>(),
                It.IsAny<PartitionKey?>(), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(CosmosStatus(HttpStatusCode.PreconditionFailed));
        var sut = _mocker.CreateInstance<XDailyPostSpendStore>();

        // Act
        var reserved = await sut.TryReserveAsync(Today, 10);

        // Assert
        reserved.Should().BeFalse();
    }

    [Fact(DisplayName =
        "When no spend document exists yet, then the first reservation creates it for the day with one post.")]
    public async Task first_reservation_creates_the_document()
    {
        // Arrange
        StoredDoc(null);
        var sut = _mocker.CreateInstance<XDailyPostSpendStore>();

        // Act
        var reserved = await sut.TryReserveAsync(Today, 10);

        // Assert
        reserved.Should().BeTrue();
        _mocker.GetMock<Container>().Verify(x => x.CreateItemAsync(
            It.Is<XDailyPostSpend>(d => d.Posts == 1 && d.Day == Today.ToString("yyyy-MM-dd")),
            It.IsAny<PartitionKey?>(), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "When a slot is released for the stored day, then the count drops by one, because a post that did not go out must not consume budget.")]
    public async Task release_decrements_the_same_day()
    {
        // Arrange
        StoredDoc(new XDailyPostSpend { Day = Today.ToString("yyyy-MM-dd"), Posts = 4 });
        var sut = _mocker.CreateInstance<XDailyPostSpendStore>();

        // Act
        await sut.ReleaseAsync(Today);

        // Assert
        VerifyReplaced(d => d.Posts == 3, Times.Once());
    }

    [Fact(DisplayName =
        "When a slot is released after the UTC day has rolled over, then the new day's count is left alone, because the release belongs to the previous day.")]
    public async Task release_for_another_day_changes_nothing()
    {
        // Arrange
        StoredDoc(new XDailyPostSpend { Day = Today.ToString("yyyy-MM-dd"), Posts = 4 });
        var sut = _mocker.CreateInstance<XDailyPostSpendStore>();

        // Act
        await sut.ReleaseAsync(Today.AddDays(-1));

        // Assert
        VerifyReplaced(_ => true, Times.Never());
    }
}
