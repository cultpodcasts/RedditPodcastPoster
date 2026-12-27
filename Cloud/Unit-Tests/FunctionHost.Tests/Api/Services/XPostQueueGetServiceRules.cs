using Api.Models;
using Api.Services.XPostOrder;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.SocialPosting.Episodes;
using RedditPodcastPoster.Twitter.Configuration;
using RedditPodcastPoster.Twitter.Posters;
using Xunit;

namespace FunctionHost.Tests.Api.Services;

public class XPostQueueGetServiceRules
{
    private readonly AutoMocker _mocker = new();
    private readonly PodcastEpisode _newest = Item("newest", 1, null);
    private readonly PodcastEpisode _film = Item("film", 5, "Film");
    private readonly PodcastEpisode _older = Item("older", 30, null);

    public XPostQueueGetServiceRules()
    {
        _mocker.GetMock<IPodcastEpisodeProvider>()
            .Setup(x => x.GetUntweetedPodcastEpisodes(true, null))
            .ReturnsAsync(new[] { _older, _newest });
        _mocker.GetMock<ICataloguePlayableSocialPosts>()
            .Setup(x => x.GetUntweeted())
            .ReturnsAsync(new[] { _film });
        _mocker.GetMock<IXPostRankingInputs>()
            .Setup(x => x.GetHeroEpisodeIds())
            .ReturnsAsync(new HashSet<Guid> { _older.Episode.Id });
        _mocker.Use<TimeProvider>(TimeProvider.System);
        _mocker.Use(Options.Create(new TwitterOptions { DailyBudgetDollars = 0.40m, UrlPostCostDollars = 0.20m }));
    }

    private static PodcastEpisode Item(string title, int hoursAgo, string? kind) =>
        new(new Podcast { Id = Guid.NewGuid(), Name = title + " parent" },
            new Episode { Id = Guid.NewGuid(), Title = title, ReleaseUtc = DateTime.UtcNow.AddHours(-hoursAgo) })
        {
            ContentKind = kind
        };

    private Task<XPostQueueGetResult> Get() =>
        _mocker.CreateInstance<XPostQueueGetService>().GetAsync(CancellationToken.None);

    [Fact(DisplayName =
        "The queue lists heroes first and then the newest releases, podcast and catalogue items together, because that is the order the Tweeter posts when nothing is saved.")]
    public async Task default_order_is_the_tweeters()
    {
        // Arrange
        var expected = new[] { _older.Episode.Id, _newest.Episode.Id, _film.Episode.Id };

        // Act
        var result = await Get();

        // Assert
        result.Status.Should().Be(XPostQueueGetStatus.Ok);
        result.Items!.Select(x => x.Id).Should().Equal(expected);
        result.Items!.Select(x => x.Hero).Should().Equal(true, false, false);
    }

    [Fact(DisplayName =
        "Each queue entry names its kind, title, parent and release, so the curator can tell the items apart.")]
    public async Task entry_describes_the_item()
    {
        // Arrange
        var film = _film;

        // Act
        var result = await Get();

        // Assert
        var entry = result.Items!.Single(x => x.Id == film.Episode.Id);
        entry.Kind.Should().Be("Film");
        entry.Title.Should().Be("film");
        entry.ParentName.Should().Be("film parent");
        entry.ReleaseUtc.Should().Be(film.Episode.ReleaseUtc);
        result.Items!.Single(x => x.Id == _newest.Episode.Id).Kind.Should().Be("Episode");
    }

    [Fact(DisplayName =
        "Only the items that fit what is left of today's X budget are marked as fitting.")]
    public async Task budget_left_today_marks_what_fits()
    {
        // Arrange
        _mocker.GetMock<IXDailyPostSpendStore>()
            .Setup(x => x.GetPostsAsync(It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        // Act
        var result = await Get();

        // Assert
        result.Items!.Select(x => x.FitsBudget).Should().Equal(true, false, false);
    }

    [Fact(DisplayName =
        "Reading the queue reserves no budget and reads no saved order, because it is a query of the default order.")]
    public async Task query_changes_nothing()
    {
        // Arrange
        var spend = _mocker.GetMock<IXDailyPostSpendStore>();

        // Act
        var result = await Get();

        // Assert
        result.Items.Should().NotBeEmpty();
        spend.Verify(x => x.TryReserveAsync(It.IsAny<DateOnly>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Never);
        spend.Verify(x => x.ReleaseAsync(It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()), Times.Never);
        _mocker.GetMock<IXPostRankingInputs>().Verify(x => x.GetCuratorRanks(), Times.Never);
    }

    [Fact(DisplayName =
        "When the catalogue candidates cannot be read, then the query fails, because a partial queue would look like the whole one.")]
    public async Task unreadable_candidates_fail_the_query()
    {
        // Arrange
        _mocker.GetMock<ICataloguePlayableSocialPosts>()
            .Setup(x => x.GetUntweeted())
            .ThrowsAsync(new InvalidOperationException("read"));

        // Act
        var result = await Get();

        // Assert
        result.Status.Should().Be(XPostQueueGetStatus.Failed);
    }
}
