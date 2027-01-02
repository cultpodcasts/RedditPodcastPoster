using System.Net;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.LateUploads;
using RedditPodcastPoster.Persistence.Repositories;

namespace RedditPodcastPoster.Persistence.Tests;

/// <summary>#2308: a held late upload stays until someone decides.</summary>
public class LateUploadHoldStoreRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<int?> _ttls = [];

    public LateUploadHoldStoreRules()
    {
        _mocker.GetMock<Container>()
            .Setup(c => c.UpsertItemAsync(
                It.IsAny<LateUploadHold>(), It.IsAny<PartitionKey?>(), It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .Callback<LateUploadHold, PartitionKey?, ItemRequestOptions, CancellationToken>(
                (hold, _, _, _) => _ttls.Add(hold.TimeToLiveSeconds))
            .ReturnsAsync(Mock.Of<ItemResponse<LateUploadHold>>());
    }

    [Theory(DisplayName =
        "An undecided hold and a do-not-add decision never expire; a joined or added one expires after 30 days.")]
    [InlineData(LateUploadHoldState.Open, null, false)]
    [InlineData(LateUploadHoldState.AwaitingApproval, null, false)]
    [InlineData(LateUploadHoldState.Applying, LateUploadChoice.NewEpisode, false)]
    [InlineData(LateUploadHoldState.Decided, LateUploadChoice.DoNotAdd, false)]
    [InlineData(LateUploadHoldState.Decided, LateUploadChoice.NewEpisode, true)]
    [InlineData(LateUploadHoldState.Decided, LateUploadChoice.SameEpisode, true)]
    public async Task ttl_follows_the_decision(LateUploadHoldState state, LateUploadChoice? choice, bool expires)
    {
        // Arrange
        var sut = _mocker.CreateInstance<LateUploadHoldStore>();
        var hold = new LateUploadHold
        {
            Id = _fixture.CreateGuid(),
            State = state,
            Decision = choice == null ? null : new LateUploadDecision { Choice = choice.Value },
            TimeToLiveSeconds = _fixture.Create<int>()
        };

        // Act
        await sut.Save(hold);

        // Assert
        _ttls.Should().Equal(expires ? (int) TimeSpan.FromDays(30).TotalSeconds : null);
    }

    [Fact(DisplayName = "A replace over a hold that changed since it was read answers false and writes nothing.")]
    public async Task stale_replace_is_refused()
    {
        // Arrange
        var etag = _fixture.Create<string>();
        _mocker.GetMock<Container>()
            .Setup(c => c.ReplaceItemAsync(
                It.IsAny<LateUploadHold>(), It.IsAny<string>(), It.IsAny<PartitionKey?>(),
                It.Is<ItemRequestOptions>(o => o.IfMatchEtag == etag), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new CosmosException(string.Empty, HttpStatusCode.PreconditionFailed, 0, string.Empty, 0));
        var sut = _mocker.CreateInstance<LateUploadHoldStore>();

        // Act
        var replaced = await sut.TryReplace(new LateUploadHold { Id = _fixture.CreateGuid(), ETag = etag });

        // Assert
        replaced.Should().BeFalse();
    }
}
