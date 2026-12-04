using System.Net;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Persistence.Abstractions.Factories;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Persistence.Extensions;
using RedditPodcastPoster.Persistence.Repositories;

namespace RedditPodcastPoster.Persistence.Tests;

public class ParentKindTransferJobStoreRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<(Guid Id, int? Ttl, ParentKindTransferJobPhase Phase)> _upserts = [];
    private readonly Guid _podcastId;

    public ParentKindTransferJobStoreRules()
    {
        _podcastId = _fixture.CreateGuid();
        _mocker.GetMock<Container>()
            .Setup(c => c.UpsertItemAsync(
                It.IsAny<ParentKindTransferJob>(), It.IsAny<PartitionKey?>(), It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .Callback<ParentKindTransferJob, PartitionKey?, ItemRequestOptions, CancellationToken>(
                (job, _, _, _) => _upserts.Add((job.Id, job.TimeToLiveSeconds, job.Phase)))
            .ReturnsAsync(Mock.Of<ItemResponse<ParentKindTransferJob>>());
    }

    private static CosmosException CosmosStatus(HttpStatusCode status) => new("synthetic", status, 0, string.Empty, 0);

    [Fact(DisplayName =
        "Save sets the Cosmos ttl to the 7-day default and upserts under the deterministic job id, because a " +
        "job without ttl would live in Cosmos forever.")]
    public async Task save_sets_default_ttl_and_deterministic_id()
    {
        // Arrange
        var job = new ParentKindTransferJob
        {
            PodcastId = _podcastId,
            Phase = ParentKindTransferJobPhase.Queued,
            TimeToLiveSeconds = null
        };
        var sut = _mocker.CreateInstance<ParentKindTransferJobStore>();

        // Act
        await sut.Save(job);

        // Assert
        ParentKindTransferJob.DefaultTimeToLiveSeconds.Should().Be((int)TimeSpan.FromDays(7).TotalSeconds);
        _upserts.Should().ContainSingle().Which.Should().Be(
            (ParentKindTransferJob.IdFor(_podcastId), ParentKindTransferJob.DefaultTimeToLiveSeconds,
                ParentKindTransferJobPhase.Queued));
        _mocker.GetMock<Container>().Verify(c => c.UpsertItemAsync(
            It.IsAny<ParentKindTransferJob>(),
            new PartitionKey(ParentKindTransferJob.IdFor(_podcastId).ToString()),
            It.IsAny<ItemRequestOptions>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "Save overwrites a missing or shorter caller-supplied ttl with the default, because the store (not each " +
        "writer) guarantees every job document expires.")]
    public async Task save_reasserts_default_ttl_over_caller_value()
    {
        // Arrange
        var shortTtl = _fixture.Create<int>() % 1000;
        var sut = _mocker.CreateInstance<ParentKindTransferJobStore>();

        // Act
        await sut.Save(new ParentKindTransferJob
        {
            PodcastId = _podcastId, Phase = ParentKindTransferJobPhase.Failed, TimeToLiveSeconds = shortTtl
        });
        await sut.Save(new ParentKindTransferJob
        {
            PodcastId = _podcastId, Phase = ParentKindTransferJobPhase.Failed, TimeToLiveSeconds = null
        });

        // Assert
        _upserts.Should().HaveCount(2);
        _upserts.Should().OnlyContain(u => u.Ttl == ParentKindTransferJob.DefaultTimeToLiveSeconds);
    }

    [Fact(DisplayName =
        "Every phase write (Queued, Running, then Completed) upserts with the full default ttl again, so the " +
        "expiry clock restarts on each transition and a live transfer's job never expires mid-flight.")]
    public async Task each_phase_write_refreshes_the_ttl()
    {
        // Arrange
        var sut = _mocker.CreateInstance<ParentKindTransferJobStore>();
        ParentKindTransferJobPhase[] phases =
        [
            ParentKindTransferJobPhase.Queued,
            ParentKindTransferJobPhase.Running,
            ParentKindTransferJobPhase.Completed
        ];

        // Act
        foreach (var phase in phases)
        {
            await sut.Save(new ParentKindTransferJob { PodcastId = _podcastId, Phase = phase });
        }

        // Assert
        _upserts.Select(u => u.Phase).Should().Equal(phases);
        _upserts.Should().OnlyContain(u =>
            u.Ttl == ParentKindTransferJob.DefaultTimeToLiveSeconds &&
            u.Id == ParentKindTransferJob.IdFor(_podcastId));
    }

    [Fact(DisplayName =
        "Get returns null (no job) instead of throwing when the job document is gone, either never written or " +
        "expired by Cosmos ttl, so callers can fall back to deriving status from the podcast and new parent.")]
    public async Task get_returns_null_when_job_expired()
    {
        // Arrange
        var jobId = ParentKindTransferJob.IdFor(_podcastId);
        _mocker.GetMock<Container>()
            .Setup(c => c.ReadItemAsync<ParentKindTransferJob>(
                jobId.ToString(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(CosmosStatus(HttpStatusCode.NotFound));
        var sut = _mocker.CreateInstance<ParentKindTransferJobStore>();

        // Act
        var job = await sut.Get(_podcastId);

        // Assert
        job.Should().BeNull();
    }

    [Fact(DisplayName =
        "IParentKindTransferJobStore is wired to CreateParentKindTransferJobsContainer and never " +
        "CreateLookUpsContainer, because the short-lived kind-transfer status must live in its dedicated TTL " +
        "container rather than LookUps.")]
    public void store_uses_the_dedicated_parent_kind_transfer_jobs_container()
    {
        // Arrange
        var factory = _mocker.GetMock<ICosmosDbContainerFactory>();
        factory.Setup(f => f.CreateParentKindTransferJobsContainer())
            .Returns(_mocker.GetMock<Container>().Object);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRepositories();
        services.Remove(services.First(d => d.ServiceType == typeof(ICosmosDbContainerFactory)));
        services.AddSingleton(factory.Object);
        using var provider = services.BuildServiceProvider();

        // Act
        var store = provider.GetRequiredService<IParentKindTransferJobStore>();

        // Assert
        store.Should().BeOfType<ParentKindTransferJobStore>();
        factory.Verify(f => f.CreateParentKindTransferJobsContainer(), Times.Once);
        factory.Verify(f => f.CreateLookUpsContainer(), Times.Never);
    }

    [Fact(DisplayName =
        "Get still surfaces a non-NotFound Cosmos failure, because only an absent job is tolerated and a real " +
        "outage must not be mistaken for an expired job.")]
    public async Task get_propagates_other_cosmos_failures()
    {
        // Arrange
        _mocker.GetMock<Container>()
            .Setup(c => c.ReadItemAsync<ParentKindTransferJob>(
                It.IsAny<string>(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(CosmosStatus(HttpStatusCode.ServiceUnavailable));
        var sut = _mocker.CreateInstance<ParentKindTransferJobStore>();

        // Act
        var act = () => sut.Get(_podcastId);

        // Assert
        await act.Should().ThrowAsync<CosmosException>();
    }
}
