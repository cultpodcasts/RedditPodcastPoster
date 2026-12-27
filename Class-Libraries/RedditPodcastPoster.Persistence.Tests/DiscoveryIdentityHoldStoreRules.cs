using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Persistence.Providers;
using RedditPodcastPoster.Persistence.Repositories;

namespace RedditPodcastPoster.Persistence.Tests;

/// <summary>#1703: a discovery identity hold is operational curator state with a per-item ttl, in its own container.</summary>
public class DiscoveryIdentityHoldStoreRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly JsonSerializerOptionsProvider _optionsProvider = new();
    private readonly List<(Guid Id, int? Ttl, DiscoveryIdentityHoldState State)> _upserts = [];

    public DiscoveryIdentityHoldStoreRules()
    {
        _mocker.GetMock<Container>()
            .Setup(c => c.UpsertItemAsync(
                It.IsAny<DiscoveryIdentityHold>(), It.IsAny<PartitionKey?>(), It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .Callback<DiscoveryIdentityHold, PartitionKey?, ItemRequestOptions, CancellationToken>(
                (hold, _, _, _) => _upserts.Add((hold.Id, hold.TimeToLiveSeconds, hold.State)))
            .ReturnsAsync(Mock.Of<ItemResponse<DiscoveryIdentityHold>>());
    }

    [Fact(DisplayName =
        "Save sets the ttl from the state, an open hold 30 days and a resolved or dismissed one 7 days, over any caller " +
        "value, because a hold without ttl would live in Cosmos forever.")]
    public async Task save_sets_the_ttl_from_the_state()
    {
        // Arrange
        var sut = _mocker.CreateInstance<DiscoveryIdentityHoldStore>();
        var id = _fixture.CreateGuid();

        // Act
        await sut.Save(new DiscoveryIdentityHold { Id = id, State = DiscoveryIdentityHoldState.Open, TimeToLiveSeconds = null });
        await sut.Save(new DiscoveryIdentityHold { Id = id, State = DiscoveryIdentityHoldState.Resolved, TimeToLiveSeconds = 5 });
        await sut.Save(new DiscoveryIdentityHold { Id = id, State = DiscoveryIdentityHoldState.Dismissed, TimeToLiveSeconds = -1 });

        // Assert
        DiscoveryIdentityHold.OpenTimeToLiveSeconds.Should().Be((int)TimeSpan.FromDays(30).TotalSeconds);
        DiscoveryIdentityHold.FinishedTimeToLiveSeconds.Should().Be((int)TimeSpan.FromDays(7).TotalSeconds);
        _upserts.Select(u => (u.State, u.Ttl)).Should().Equal(
            (DiscoveryIdentityHoldState.Open, DiscoveryIdentityHold.OpenTimeToLiveSeconds),
            (DiscoveryIdentityHoldState.Resolved, DiscoveryIdentityHold.FinishedTimeToLiveSeconds),
            (DiscoveryIdentityHoldState.Dismissed, DiscoveryIdentityHold.FinishedTimeToLiveSeconds));
        _upserts.Should().OnlyContain(u => u.Id == id);
    }

    [Fact(DisplayName =
        "Get answers null when Cosmos says 404 (never written or expired by ttl), because readers must treat an absent " +
        "hold as no hold.")]
    public async Task get_answers_null_for_a_missing_hold()
    {
        // Arrange
        _mocker.GetMock<Container>()
            .Setup(c => c.ReadItemAsync<DiscoveryIdentityHold>(
                It.IsAny<string>(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new CosmosException("synthetic", System.Net.HttpStatusCode.NotFound, 0, string.Empty, 0));
        var sut = _mocker.CreateInstance<DiscoveryIdentityHoldStore>();

        // Act
        var hold = await sut.Get(_fixture.CreateGuid());

        // Assert
        hold.Should().BeNull();
    }

    [Fact(DisplayName =
        "The hold writes its ttl as \"ttl\" (not timeToLiveSeconds), carries the DiscoveryIdentityHold discriminator and " +
        "round-trips its candidates and preselection, because Cosmos only expires an item on ttl and the picker needs them back.")]
    public void the_hold_serialises_ttl_discriminator_and_candidates()
    {
        // Arrange
        var preselected = _fixture.CreateGuid();
        var hold = new DiscoveryIdentityHold
        {
            Id = _fixture.CreateGuid(),
            Candidates =
            [
                new DiscoveryIdentityHoldCandidate { PodcastId = preselected, Name = _fixture.CreateTitle() },
                new DiscoveryIdentityHoldCandidate { PodcastId = _fixture.CreateGuid(), Name = _fixture.CreateTitle() }
            ],
            PreselectedPodcastId = preselected
        };
        var options = _optionsProvider.GetJsonSerializerOptions();

        // Act
        var json = JsonSerializer.SerializeToNode(hold, options)!.AsObject();
        var read = json.Deserialize<DiscoveryIdentityHold>(options)!;

        // Assert
        json["ttl"]!.GetValue<int>().Should().Be(DiscoveryIdentityHold.OpenTimeToLiveSeconds);
        json.ContainsKey("timeToLiveSeconds").Should().BeFalse();
        json["type"]!.GetValue<string>().Should().Be(nameof(ModelType.DiscoveryIdentityHold));
        json["state"]!.GetValue<string>().Should().Be("Open");
        read.Candidates.Select(x => x.PodcastId).Should().Equal(hold.Candidates.Select(x => x.PodcastId));
        read.PreselectedPodcastId.Should().Be(preselected);
    }
}
