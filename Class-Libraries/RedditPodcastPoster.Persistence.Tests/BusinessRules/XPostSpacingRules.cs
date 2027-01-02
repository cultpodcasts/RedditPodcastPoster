using System.Net;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Social;
using RedditPodcastPoster.Persistence.Lookups;

namespace RedditPodcastPoster.Persistence.Tests.BusinessRules;

/// <summary>
/// Automatic X posts are spread over the UTC day (#2268). The store runs against an in-memory LookUps document, and
/// an hourly run is modelled as: claim, then reserve a daily slot, giving the claim back when the day is full.
/// </summary>
public class XPostSpacingRules
{
    private readonly AutoMocker _mocker = new();
    private XDailyPostSpend? _stored;

    public XPostSpacingRules()
    {
        var container = _mocker.GetMock<Container>();
        container
            .Setup(x => x.ReadItemAsync<XDailyPostSpend>(It.IsAny<string>(), It.IsAny<PartitionKey>(),
                It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _stored == null
                ? throw new CosmosException("synthetic", HttpStatusCode.NotFound, 0, string.Empty, 0)
                : Response(Copy(_stored)));
        container
            .Setup(x => x.CreateItemAsync(It.IsAny<XDailyPostSpend>(), It.IsAny<PartitionKey?>(),
                It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .Callback<XDailyPostSpend, PartitionKey?, ItemRequestOptions, CancellationToken>((d, _, _, _) =>
                _stored = Copy(d));
        container
            .Setup(x => x.ReplaceItemAsync(It.IsAny<XDailyPostSpend>(), It.IsAny<string>(),
                It.IsAny<PartitionKey?>(), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .Callback<XDailyPostSpend, string, PartitionKey?, ItemRequestOptions, CancellationToken>(
                (d, _, _, _, _) => _stored = Copy(d));
    }

    private static XDailyPostSpend Copy(XDailyPostSpend source) => new()
    {
        Day = source.Day,
        Posts = source.Posts,
        LastAutomaticPostUtc = source.LastAutomaticPostUtc,
        PreviousAutomaticPostUtc = source.PreviousAutomaticPostUtc,
        LastManualPostUtc = source.LastManualPostUtc
    };

    private static ItemResponse<XDailyPostSpend> Response(XDailyPostSpend doc)
    {
        var response = new AutoMocker().GetMock<ItemResponse<XDailyPostSpend>>();
        response.SetupGet(x => x.Resource).Returns(doc);
        response.SetupGet(x => x.ETag).Returns("etag");
        return response.Object;
    }

    /// <summary>The Indexer's hourly run, three minutes past the hour.</summary>
    private static DateTime Run(int day, int hour) =>
        DomainTestFixture.UtcToday.AddDays(day).AddHours(hour).AddMinutes(3);

    private static async Task<bool> TryPost(XDailyPostSpendStore store, DateTime now, int cap)
    {
        if (await store.ClaimAutomaticPostAsync(now, cap) != null)
        {
            return false;
        }

        if (await store.TryReserveAsync(DateOnly.FromDateTime(now), cap))
        {
            return true;
        }

        await store.ReleaseAutomaticPostAsync(now);
        return false;
    }

    private static async Task<List<int>> PostedHours(XDailyPostSpendStore store, int day, int cap, int fromHour = 0)
    {
        var posted = new List<int>();
        for (var hour = fromHour; hour < 24; hour++)
        {
            if (await TryPost(store, Run(day, hour), cap))
            {
                posted.Add(hour);
            }
        }

        return posted;
    }

    [Theory(DisplayName =
        "With a daily budget of N posts and an hourly run, exactly N automatic posts go out each UTC day, about 24/N hours apart, including across midnight, because the spacing follows the configured budget and post cost.")]
    [InlineData(1, new[] { 0 })]
    [InlineData(3, new[] { 0, 8, 16 })]
    [InlineData(5, new[] { 0, 5, 10, 15, 20 })]
    [InlineData(10, new[] { 0, 3, 5, 8, 10, 12, 15, 17, 20, 22 })]
    public async Task posts_are_spread_over_each_day(int cap, int[] expectedHours)
    {
        // Arrange
        var sut = _mocker.CreateInstance<XDailyPostSpendStore>();

        // Act
        var first = await PostedHours(sut, day: 0, cap);
        var second = await PostedHours(sut, day: 1, cap);

        // Assert
        first.Should().Equal(expectedHours);
        second.Should().Equal(expectedHours);
    }

    [Fact(DisplayName =
        "When earlier windows passed with nothing to post, then posting resumes at one per window and no two posts run back to back, because a missed slot is lost and never made up in a burst.")]
    public async Task missed_windows_do_not_cause_a_burst()
    {
        // Arrange
        var sut = _mocker.CreateInstance<XDailyPostSpendStore>();

        // Act
        var posted = await PostedHours(sut, day: 0, cap: 5, fromHour: 9);

        // Assert
        posted.Should().Equal(9, 12, 15, 20);
    }

    [Fact(DisplayName =
        "When a claimed post did not go out and the claim is released, then the next run may post, because a failure does not use up the window.")]
    public async Task released_claim_leaves_the_window_free()
    {
        // Arrange
        var sut = _mocker.CreateInstance<XDailyPostSpendStore>();
        await sut.ClaimAutomaticPostAsync(Run(0, 0), 5);
        await sut.ReleaseAutomaticPostAsync(Run(0, 0));

        // Act
        var nextDue = await sut.ClaimAutomaticPostAsync(Run(0, 1), 5);

        // Assert
        nextDue.Should().BeNull();
    }

    [Theory(DisplayName =
        "When a post is made by hand, then the next automatic post waits as if the hand-made post had been automatic, because a post by hand delays the next automatic one.")]
    [InlineData(1, false)]
    [InlineData(4, false)]
    [InlineData(5, true)]
    public async Task manual_post_delays_the_next_automatic_post(int hour, bool due)
    {
        // Arrange
        var sut = _mocker.CreateInstance<XDailyPostSpendStore>();
        await sut.RecordManualPostAsync(Run(0, 0));

        // Act
        var nextDue = await sut.ClaimAutomaticPostAsync(Run(0, hour), 5);

        // Assert
        (nextDue == null).Should().Be(due);
    }

    [Fact(DisplayName =
        "When an automatic claim made after a post by hand is released, then spacing still counts from the post by hand, because that post did go out.")]
    public async Task releasing_a_claim_keeps_the_manual_post()
    {
        // Arrange
        var sut = _mocker.CreateInstance<XDailyPostSpendStore>();
        await sut.RecordManualPostAsync(Run(0, 5));
        await sut.ClaimAutomaticPostAsync(Run(0, 10), 5);
        await sut.ReleaseAutomaticPostAsync(Run(0, 10));

        // Act
        var nextDue = await sut.ClaimAutomaticPostAsync(Run(0, 6), 5);

        // Assert
        nextDue.Should().NotBeNull();
    }

    [Fact(DisplayName =
        "When a post by hand is recorded late with an earlier time than the stored one, then the later time is kept, because spacing counts from the latest post.")]
    public async Task an_earlier_manual_post_does_not_replace_a_later_one()
    {
        // Arrange
        var sut = _mocker.CreateInstance<XDailyPostSpendStore>();
        await sut.RecordManualPostAsync(Run(0, 8));

        // Act
        await sut.RecordManualPostAsync(Run(0, 2));

        // Assert
        _stored!.LastManualPostUtc.Should().Be(Run(0, 8));
    }

    [Fact(DisplayName =
        "When the day's budget is already spent, for example after the budget is lowered, then spacing never lets another automatic post out, because the daily budget is still never exceeded.")]
    public async Task spacing_never_exceeds_the_daily_budget()
    {
        // Arrange
        _stored = new XDailyPostSpend
        {
            Day = DateOnly.FromDateTime(DomainTestFixture.UtcToday).ToString("yyyy-MM-dd"),
            Posts = 3
        };
        var sut = _mocker.CreateInstance<XDailyPostSpendStore>();

        // Act
        var posted = await PostedHours(sut, day: 0, cap: 3);

        // Assert
        posted.Should().BeEmpty();
        _stored.Posts.Should().Be(3);
    }
}
