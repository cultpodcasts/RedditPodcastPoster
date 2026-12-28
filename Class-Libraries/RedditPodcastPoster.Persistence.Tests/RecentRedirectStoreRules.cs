using System.Net;
using AutoFixture;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Persistence.Lookups;
using Xunit;

namespace RedditPodcastPoster.Persistence.Tests;

/// <summary>The recently written redirects the loop guard reads beside the api Worker's list (#2193).</summary>
public class RecentRedirectStoreRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly DateTime _now;
    private readonly DateTime _since;
    private readonly string _etag;
    private readonly RecentRedirectWrite _fresh;
    private readonly RecentRedirectWrite _old;

    public RecentRedirectStoreRules()
    {
        _now = DateTime.SpecifyKind(_fixture.Create<DateTime>(), DateTimeKind.Utc);
        _since = _now - TimeSpan.FromMinutes(10);
        _etag = _fixture.Create<string>();
        _fresh = new RecentRedirectWrite
            { Key = _fixture.Create<string>(), Value = _fixture.Create<string>(), WrittenAtUtc = _since };
        _old = new RecentRedirectWrite
        {
            Key = _fixture.Create<string>(), Value = _fixture.Create<string>(),
            WrittenAtUtc = _since - TimeSpan.FromSeconds(1)
        };
    }

    private void ArrangeDocument()
    {
        var document = new RecentRedirectWrites { Entries = [_fresh, _old] };
        _mocker.GetMock<Container>()
            .Setup(c => c.ReadItemAsync<RecentRedirectWrites>(It.IsAny<string>(), It.IsAny<PartitionKey>(),
                It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Mock.Of<ItemResponse<RecentRedirectWrites>>(r =>
                r.Resource == document && r.ETag == _etag));
    }

    private RecentRedirectStore Store() => _mocker.CreateInstance<RecentRedirectStore>();

    [Fact(DisplayName = "Only writes inside the window are returned.")]
    public async Task only_recent_writes_are_returned()
    {
        // Arrange
        ArrangeDocument();

        // Act
        var writes = await Store().GetSince(_since);

        // Assert
        writes.Should().ContainSingle().Which.Key.Should().Be(_fresh.Key);
    }

    [Fact(DisplayName = "With nothing written yet there are no recent writes.")]
    public async Task missing_item_reads_as_no_writes()
    {
        // Arrange
        _mocker.GetMock<Container>()
            .Setup(c => c.ReadItemAsync<RecentRedirectWrites>(It.IsAny<string>(), It.IsAny<PartitionKey>(),
                It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new CosmosException("missing", HttpStatusCode.NotFound, 0, "", 0));

        // Act
        var writes = await Store().GetSince(_since);

        // Assert
        writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "A write is added with If-Match, keeping recent entries and dropping old ones, " +
                        "and is retried when another writer got in first.")]
    public async Task record_replaces_with_if_match_and_retries()
    {
        // Arrange
        ArrangeDocument();
        var key = _fixture.Create<string>();
        var saved = new List<RecentRedirectWrites>();
        _mocker.GetMock<Container>()
            .SetupSequence(c => c.ReplaceItemAsync(It.IsAny<RecentRedirectWrites>(), It.IsAny<string>(),
                It.IsAny<PartitionKey?>(), It.Is<ItemRequestOptions>(o => o.IfMatchEtag == _etag),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new CosmosException("changed", HttpStatusCode.PreconditionFailed, 0, "", 0))
            .ReturnsAsync(Mock.Of<ItemResponse<RecentRedirectWrites>>());
        _mocker.GetMock<Container>()
            .Setup(c => c.CreateItemAsync(It.IsAny<RecentRedirectWrites>(), It.IsAny<PartitionKey?>(),
                It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .Callback((RecentRedirectWrites d, PartitionKey? _, ItemRequestOptions _, CancellationToken _) =>
                saved.Add(d));

        // Act
        await Store().Record(new Dictionary<string, string> { [key] = _fixture.Create<string>() }, _now, _since);

        // Assert
        var replaces = _mocker.GetMock<Container>().Invocations
            .Where(x => x.Method.Name == nameof(Container.ReplaceItemAsync))
            .Select(x => (RecentRedirectWrites) x.Arguments[0]!)
            .ToArray();
        replaces.Should().HaveCount(2);
        replaces[1].Entries.Select(x => x.Key).Should().BeEquivalentTo([_fresh.Key, key]);
        saved.Should().BeEmpty();
    }
}
