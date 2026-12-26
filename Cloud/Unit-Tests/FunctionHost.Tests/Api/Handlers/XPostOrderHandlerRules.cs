using System.Net;
using System.Text.Json;
using Api.Handlers;
using Api.Handlers.XPostOrder;
using Api.Models;
using Api.Services.XPostOrder;
using FluentAssertions;
using Microsoft.Azure.Functions.Worker.Http;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Social;
using Xunit;

namespace FunctionHost.Tests.Api.Handlers;

public class XPostOrderHandlerRules
{
    private readonly AutoMocker _mocker = new();

    private static async Task<string> ReadBodyAsync(HttpResponseData response)
    {
        response.Body.Position = 0;
        using var reader = new StreamReader(response.Body, leaveOpen: true);
        return await reader.ReadToEndAsync();
    }

    [Fact(DisplayName =
        "When the curator order is accepted, then respond 202 with an empty body, because a command acknowledges the write and the client loads the order with GET.")]
    public async Task put_accepted_returns_202_with_empty_body()
    {
        // Arrange
        _mocker.GetMock<IXPostOrderUpdateService>()
            .Setup(s => s.UpdateAsync(It.IsAny<IReadOnlyList<XPostOrderItemRef>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new XPostOrderUpdateResult(XPostOrderUpdateStatus.Ok));
        var handler = _mocker.CreateInstance<PutXPostOrderHandler>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("PUT");

        // Act
        var result = await handler.Handle(new HandlerContext(req.Object, null),
            new global::Api.Dtos.XPostOrderUpdateRequest { Items = [] }, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await ReadBodyAsync(result)).Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When the curator order is rejected, then respond 400, because an ineligible item must be reported to the curator.")]
    public async Task put_rejected_returns_400()
    {
        // Arrange
        _mocker.GetMock<IXPostOrderUpdateService>()
            .Setup(s => s.UpdateAsync(It.IsAny<IReadOnlyList<XPostOrderItemRef>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new XPostOrderUpdateResult(XPostOrderUpdateStatus.BadRequest, "nope"));
        var handler = _mocker.CreateInstance<PutXPostOrderHandler>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("PUT");

        // Act
        var result = await handler.Handle(new HandlerContext(req.Object, null),
            new global::Api.Dtos.XPostOrderUpdateRequest { Items = [] }, CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact(DisplayName =
        "When no order has been stored, then GET returns an empty list with no updated time, because the read model is always a well-formed list.")]
    public async Task get_without_order_returns_empty_list()
    {
        // Arrange
        _mocker.GetMock<IXPostOrderGetService>()
            .Setup(s => s.GetAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new XPostOrderGetResult(XPostOrderGetStatus.Ok));
        var handler = _mocker.CreateInstance<GetXPostOrderHandler>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");

        // Act
        var result = await handler.Handle(new HandlerContext(req.Object, null), CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.OK);
        using var doc = JsonDocument.Parse(await ReadBodyAsync(result));
        doc.RootElement.GetProperty("items").GetArrayLength().Should().Be(0);
    }

    [Fact(DisplayName =
        "The queue response names each item's kind and reason and writes its release as UTC, because the page shows why an item sits where it does.")]
    public async Task queue_entries_are_mapped()
    {
        // Arrange
        var release = DateTime.SpecifyKind(DomainTestFixture.UtcToday.AddHours(10), DateTimeKind.Unspecified);
        _mocker.GetMock<IXPostQueueGetService>()
            .Setup(s => s.GetAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new XPostQueueGetResult(XPostQueueGetStatus.Ok,
            [
                new XPostQueueEntry(Guid.NewGuid(), "Film", "a", "b", release, true, true),
                new XPostQueueEntry(Guid.NewGuid(), "Episode", "c", "d", release, false, false)
            ]));
        var handler = _mocker.CreateInstance<GetXPostQueueHandler>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");

        // Act
        var result = await handler.Handle(new HandlerContext(req.Object, null), CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.OK);
        using var doc = JsonDocument.Parse(await ReadBodyAsync(result));
        var items = doc.RootElement.GetProperty("items");
        items[0].GetProperty("kind").GetString().Should().Be("Film");
        items[0].GetProperty("reason").GetString().Should().Be("Hero");
        items[0].GetProperty("release").GetString().Should().StartWith(release.ToString("yyyy-MM-dd'T'HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
        items[0].GetProperty("fitsTodaysBudget").GetBoolean().Should().BeTrue();
        items[1].GetProperty("reason").GetString().Should().Be("Release");
        items[1].GetProperty("fitsTodaysBudget").GetBoolean().Should().BeFalse();
    }

    [Fact(DisplayName =
        "When the queue cannot be read, then respond 500, because an empty queue would say nothing is eligible.")]
    public async Task unreadable_queue_returns_500()
    {
        // Arrange
        _mocker.GetMock<IXPostQueueGetService>()
            .Setup(s => s.GetAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new XPostQueueGetResult(XPostQueueGetStatus.Failed));
        var handler = _mocker.CreateInstance<GetXPostQueueHandler>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");

        // Act
        var result = await handler.Handle(new HandlerContext(req.Object, null), CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
    }

    [Fact(DisplayName =
        "When an order is stored, then GET returns its items by rank with the kind name and a UTC time, because the UI binds this read model.")]
    public async Task get_returns_items_by_rank()
    {
        // Arrange
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        _mocker.GetMock<IXPostOrderGetService>()
            .Setup(s => s.GetAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new XPostOrderGetResult(XPostOrderGetStatus.Ok, new XPostCuratorOrder
            {
                UpdatedUtc = DomainTestFixture.UtcDaysAgo(1),
                Items =
                [
                    new XPostCuratorOrderItem { Id = b, Kind = "Film", Rank = 1 },
                    new XPostCuratorOrderItem { Id = a, Kind = "Episode", Rank = 0 }
                ]
            }));
        var handler = _mocker.CreateInstance<GetXPostOrderHandler>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");

        // Act
        var result = await handler.Handle(new HandlerContext(req.Object, null), CancellationToken.None);

        // Assert
        using var doc = JsonDocument.Parse(await ReadBodyAsync(result));
        var items = doc.RootElement.GetProperty("items").EnumerateArray().ToArray();
        items.Select(x => x.GetProperty("id").GetGuid()).Should().Equal(a, b);
        items[1].GetProperty("kind").GetString().Should().Be("Film");
        DateTimeOffset.Parse(doc.RootElement.GetProperty("updatedUtc").GetString()!).Offset.Should().Be(TimeSpan.Zero);
    }

    [Theory(DisplayName =
        "An order body whose items are null, or hold a null, is refused with 400 and stores nothing, because only an " +
        "empty list clears the saved order (#1998).")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task put_with_null_items_is_refused(bool wholeListNull)
    {
        // Arrange
        var handler = _mocker.CreateInstance<PutXPostOrderHandler>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("PUT");

        // Act
        var result = await handler.Handle(new HandlerContext(req.Object, null),
            new global::Api.Dtos.XPostOrderUpdateRequest { Items = wholeListNull ? null! : [null!] },
            CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _mocker.GetMock<IXPostOrderUpdateService>().Verify(
            s => s.UpdateAsync(It.IsAny<IReadOnlyList<XPostOrderItemRef>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }
}
