using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Persistence.Providers;
using RedditPodcastPoster.Persistence.Repositories;

namespace RedditPodcastPoster.Persistence.Tests;

/// <summary>#1668: the backlog-confirm job document is operational status with a per-item ttl, in its own container.</summary>
public class BacklogConfirmJobStoreRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly JsonSerializerOptionsProvider _optionsProvider = new();
    private readonly List<(Guid Id, int? Ttl, BacklogConfirmJobPhase Phase)> _upserts = [];
    private readonly Guid _podcastId;

    public BacklogConfirmJobStoreRules()
    {
        _podcastId = _fixture.CreateGuid();
        _mocker.GetMock<Container>()
            .Setup(c => c.UpsertItemAsync(
                It.IsAny<BacklogConfirmJob>(), It.IsAny<PartitionKey?>(), It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .Callback<BacklogConfirmJob, PartitionKey?, ItemRequestOptions, CancellationToken>(
                (job, _, _, _) => _upserts.Add((job.Id, job.TimeToLiveSeconds, job.Phase)))
            .ReturnsAsync(Mock.Of<ItemResponse<BacklogConfirmJob>>());
    }

    [Fact(DisplayName =
        "Save upserts under the deterministic job id and re-asserts the 7-day ttl over any caller value, because a job " +
        "without ttl would live in Cosmos forever.")]
    public async Task save_sets_the_default_ttl_under_the_deterministic_id()
    {
        // Arrange
        var sut = _mocker.CreateInstance<BacklogConfirmJobStore>();

        // Act
        await sut.Save(new BacklogConfirmJob
        {
            PodcastId = _podcastId, Phase = BacklogConfirmJobPhase.Queued, TimeToLiveSeconds = null
        });
        await sut.Save(new BacklogConfirmJob
        {
            PodcastId = _podcastId, Phase = BacklogConfirmJobPhase.Running, TimeToLiveSeconds = 5
        });

        // Assert
        BacklogConfirmJob.DefaultTimeToLiveSeconds.Should().Be((int)TimeSpan.FromDays(7).TotalSeconds);
        _upserts.Should().HaveCount(2).And.OnlyContain(u =>
            u.Id == BacklogConfirmJob.IdFor(_podcastId) && u.Ttl == BacklogConfirmJob.DefaultTimeToLiveSeconds);
        BacklogConfirmJob.IdFor(_podcastId).Should().NotBe(_podcastId);
    }

    [Fact(DisplayName =
        "Get answers null when Cosmos says 404 (never written or expired by ttl), because readers must treat an absent " +
        "job as no job.")]
    public async Task get_answers_null_for_a_missing_job()
    {
        // Arrange
        _mocker.GetMock<Container>()
            .Setup(c => c.ReadItemAsync<BacklogConfirmJob>(
                It.IsAny<string>(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new CosmosException("synthetic", HttpStatusCode.NotFound, 0, string.Empty, 0));
        var sut = _mocker.CreateInstance<BacklogConfirmJobStore>();

        // Act
        var job = await sut.Get(_podcastId);

        // Assert
        job.Should().BeNull();
    }

    [Fact(DisplayName =
        "The job writes its ttl as \"ttl\" (not timeToLiveSeconds), carries the BacklogConfirmJob discriminator and " +
        "round-trips its progress, because Cosmos only expires an item on ttl and a resume needs the offset back.")]
    public void the_job_serialises_ttl_discriminator_and_progress()
    {
        // Arrange
        var job = new BacklogConfirmJob
        {
            PodcastId = _podcastId,
            Phase = BacklogConfirmJobPhase.Running,
            ProcessedEpisodes = _fixture.Create<int>() % 500,
            BatchSize = 25
        };
        var options = _optionsProvider.GetJsonSerializerOptions();

        // Act
        var json = JsonSerializer.SerializeToNode(job, options)!.AsObject();
        var read = json.Deserialize<BacklogConfirmJob>(options)!;

        // Assert
        json["ttl"]!.GetValue<int>().Should().Be(BacklogConfirmJob.DefaultTimeToLiveSeconds);
        json.ContainsKey("timeToLiveSeconds").Should().BeFalse();
        json["type"]!.GetValue<string>().Should().Be(nameof(ModelType.BacklogConfirmJob));
        read.ProcessedEpisodes.Should().Be(job.ProcessedEpisodes);
        read.BatchSize.Should().Be(25);
        read.Phase.Should().Be(BacklogConfirmJobPhase.Running);
    }
}
