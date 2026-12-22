using Api.Models;
using Api.Services.XPostOrder;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Social;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.SocialPosting.Episodes;
using Xunit;

namespace FunctionHost.Tests.Api.Services;

public class XPostOrderUpdateServiceRules
{
    private readonly AutoMocker _mocker = new();
    private readonly Guid _podcastEpisodeId = Guid.NewGuid();
    private readonly Guid _filmId = Guid.NewGuid();
    private List<XPostCuratorOrderItem>? _stored;

    public XPostOrderUpdateServiceRules()
    {
        _mocker.GetMock<IPodcastEpisodeProvider>()
            .Setup(x => x.GetUntweetedPodcastEpisodes(true, null))
            .ReturnsAsync(new[] { Eligible(_podcastEpisodeId, null) });
        _mocker.GetMock<ICataloguePlayableSocialPosts>()
            .Setup(x => x.GetUntweeted())
            .ReturnsAsync(new[] { Eligible(_filmId, "Film") });
        _mocker.GetMock<IXPostCuratorOrderStore>()
            .Setup(x => x.Replace(It.IsAny<IReadOnlyList<XPostCuratorOrderItem>>(), It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .Callback((IReadOnlyList<XPostCuratorOrderItem> items, DateTime _, CancellationToken _) =>
                _stored = items.ToList())
            .Returns(Task.CompletedTask);
        _mocker.Use<TimeProvider>(TimeProvider.System);
    }

    private static PodcastEpisode Eligible(Guid id, string? kind) =>
        new(new Podcast { Id = Guid.NewGuid(), Name = "p" }, new Episode { Id = id }) { ContentKind = kind };

    [Fact(DisplayName =
        "When every id is an eligible item of the stated kind, then the order is stored in list order and accepted, because the curator order is the list position.")]
    public async Task valid_list_is_stored_in_order()
    {
        // Arrange
        var sut = _mocker.CreateInstance<XPostOrderUpdateService>();

        // Act
        var result = await sut.UpdateAsync(
            [new XPostOrderItemRef(_filmId, "Film"), new XPostOrderItemRef(_podcastEpisodeId, "Episode")],
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(XPostOrderUpdateStatus.Ok);
        _stored!.Select(x => x.Id).Should().Equal(_filmId, _podcastEpisodeId);
    }

    [Fact(DisplayName =
        "When an id is not an eligible item, then the command is refused and nothing is stored, because an unknown, tweeted or held item must not enter the order.")]
    public async Task unknown_id_is_refused()
    {
        // Arrange
        var sut = _mocker.CreateInstance<XPostOrderUpdateService>();

        // Act
        var result = await sut.UpdateAsync([new XPostOrderItemRef(Guid.NewGuid(), "Episode")], CancellationToken.None);

        // Assert
        result.Status.Should().Be(XPostOrderUpdateStatus.BadRequest);
        _stored.Should().BeNull();
    }

    [Fact(DisplayName =
        "When the stated kind does not match the item's kind, then the command is refused, because the stored reference must name the right kind of item.")]
    public async Task wrong_kind_is_refused()
    {
        // Arrange
        var sut = _mocker.CreateInstance<XPostOrderUpdateService>();

        // Act
        var result = await sut.UpdateAsync([new XPostOrderItemRef(_filmId, "Episode")], CancellationToken.None);

        // Assert
        result.Status.Should().Be(XPostOrderUpdateStatus.BadRequest);
        _stored.Should().BeNull();
    }

    [Fact(DisplayName =
        "When the list repeats an id, then the first position is kept and the repeat is dropped, because an item can hold only one rank.")]
    public async Task duplicates_keep_first_position()
    {
        // Arrange
        var sut = _mocker.CreateInstance<XPostOrderUpdateService>();

        // Act
        var result = await sut.UpdateAsync(
        [
            new XPostOrderItemRef(_filmId, "Film"),
            new XPostOrderItemRef(_podcastEpisodeId, "Episode"),
            new XPostOrderItemRef(_filmId, "Film")
        ], CancellationToken.None);

        // Assert
        result.Status.Should().Be(XPostOrderUpdateStatus.Ok);
        _stored!.Select(x => x.Id).Should().Equal(_filmId, _podcastEpisodeId);
    }

    [Fact(DisplayName =
        "When the list is longer than the cap, then the command is refused, because no more than the largest daily budget could ever post.")]
    public async Task over_cap_is_refused()
    {
        // Arrange
        var sut = _mocker.CreateInstance<XPostOrderUpdateService>();
        var items = Enumerable.Range(0, XPostOrderUpdateService.MaxItems + 1)
            .Select(_ => new XPostOrderItemRef(Guid.NewGuid(), "Episode")).ToArray();

        // Act
        var result = await sut.UpdateAsync(items, CancellationToken.None);

        // Assert
        result.Status.Should().Be(XPostOrderUpdateStatus.BadRequest);
        _stored.Should().BeNull();
    }

    [Fact(DisplayName =
        "When the list is empty, then the stored order is cleared without looking up eligible items, because an empty list is how the curator removes the order.")]
    public async Task empty_list_clears_the_order()
    {
        // Arrange
        var sut = _mocker.CreateInstance<XPostOrderUpdateService>();

        // Act
        var result = await sut.UpdateAsync([], CancellationToken.None);

        // Assert
        result.Status.Should().Be(XPostOrderUpdateStatus.Ok);
        _stored.Should().BeEmpty();
        _mocker.GetMock<IPodcastEpisodeProvider>().VerifyNoOtherCalls();
    }

    [Fact(DisplayName =
        "When the store fails, then the result is Failed and does not throw, because the Api answers a 500 rather than crashing.")]
    public async Task store_failure_is_reported()
    {
        // Arrange
        _mocker.GetMock<IXPostCuratorOrderStore>()
            .Setup(x => x.Replace(It.IsAny<IReadOnlyList<XPostCuratorOrderItem>>(), It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("boom"));
        var sut = _mocker.CreateInstance<XPostOrderUpdateService>();

        // Act
        var result = await sut.UpdateAsync([new XPostOrderItemRef(_filmId, "Film")], CancellationToken.None);

        // Assert
        result.Status.Should().Be(XPostOrderUpdateStatus.Failed);
    }
}
