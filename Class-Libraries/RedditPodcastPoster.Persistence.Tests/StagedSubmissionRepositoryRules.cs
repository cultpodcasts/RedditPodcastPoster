using System.Net;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Serialization;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Persistence.Abstractions.Factories;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Persistence.Extensions;
using RedditPodcastPoster.Persistence.Repositories;

namespace RedditPodcastPoster.Persistence.Tests;

/// <summary>
/// #1678 / #1211: staged submits live in their own TTL container. The repository, not each writer, guarantees every
/// item expires on the schedule Jon chose (pending 14 days, finished 7 days) and that the expiry shown to curators is
/// the one Cosmos enforces.
/// </summary>
public class StagedSubmissionRepositoryRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<(Guid Id, PartitionKey? PartitionKey, StagedSubmission Item)> _upserts = [];
    private DateTimeOffset _now;
    private string _replacedEtag;

    public StagedSubmissionRepositoryRules()
    {
        _now = UtcDateTimes.ToUtcOffset(DomainTestFixture.UtcAtTime(
            -(_fixture.Create<int>() % 300 + 1), TimeSpan.FromMinutes(_fixture.Create<int>() % 1439 + 1)));
        _replacedEtag = _fixture.Create<string>();
        _mocker.GetMock<TimeProvider>().Setup(t => t.GetUtcNow()).Returns(() => _now);
        _mocker.GetMock<Container>()
            .Setup(c => c.UpsertItemAsync(
                It.IsAny<StagedSubmission>(), It.IsAny<PartitionKey?>(), It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .Callback<StagedSubmission, PartitionKey?, ItemRequestOptions, CancellationToken>(
                (item, pk, _, _) => _upserts.Add((item.Id, pk, item)))
            .ReturnsAsync(Mock.Of<ItemResponse<StagedSubmission>>());
        var replaceResponse = _mocker.GetMock<ItemResponse<StagedSubmission>>();
        replaceResponse.SetupGet(r => r.ETag).Returns(() => _replacedEtag);
        _mocker.GetMock<Container>()
            .Setup(c => c.ReplaceItemAsync(
                It.IsAny<StagedSubmission>(), It.IsAny<string>(), It.IsAny<PartitionKey?>(),
                It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(replaceResponse.Object);
    }

    private StagedSubmission CreateStagedSubmission(StagedSubmissionState state = StagedSubmissionState.Staged) =>
        new()
        {
            Id = _fixture.CreateGuid(),
            State = state,
            SubmittedUrl = _fixture.Create<Uri>(),
            Submitter = new StagedSubmissionSubmitter
            {
                Subject = _fixture.Create<string>(),
                Permission = _fixture.Create<string>()
            }
        };

    private static CosmosException CosmosStatus(HttpStatusCode status) => new("synthetic", status, 0, string.Empty, 0);

    [Fact(DisplayName =
        "When a new staged submission is saved, then it is upserted under its own id as partition key with createdAt " +
        "and updatedAt set to now (UTC) and a 14-day ttl whose expiresAt matches, because Close keeps an item " +
        "pending for 14 days and the expiry shown to curators must be the one Cosmos enforces.")]
    public async Task save_stamps_times_and_pending_ttl()
    {
        // Arrange
        var item = CreateStagedSubmission();
        var sut = _mocker.CreateInstance<StagedSubmissionRepository>();

        // Act
        await sut.Save(item);

        // Assert
        StagedSubmissionTtl.PendingSeconds.Should().Be((int)TimeSpan.FromDays(14).TotalSeconds);
        var saved = _upserts.Should().ContainSingle().Which;
        saved.PartitionKey.Should().Be(new PartitionKey(item.Id.ToString()));
        saved.Item.CreatedAt.Should().Be(_now.UtcDateTime);
        saved.Item.UpdatedAt.Should().Be(_now.UtcDateTime);
        saved.Item.CreatedAt.Kind.Should().Be(DateTimeKind.Utc);
        saved.Item.TimeToLiveSeconds.Should().Be(StagedSubmissionTtl.PendingSeconds);
        saved.Item.ExpiresAt.Should().Be(_now.UtcDateTime.AddDays(14));
    }

    [Theory(DisplayName =
        "When a staged submission is saved, then its ttl follows its state: pending states (Staged, awaiting " +
        "supervisor review, Committing) keep 14 days and finished states (Committed, Discarded) keep 7 days, " +
        "because a finished item is only kept for idempotent retries and audit.")]
    [InlineData(StagedSubmissionState.Staged, 14)]
    [InlineData(StagedSubmissionState.AwaitingSupervisorReview, 14)]
    [InlineData(StagedSubmissionState.Committing, 14)]
    [InlineData(StagedSubmissionState.Committed, 7)]
    [InlineData(StagedSubmissionState.Discarded, 7)]
    public async Task save_sets_ttl_by_state(StagedSubmissionState state, int days)
    {
        // Arrange
        var item = CreateStagedSubmission(state);
        var sut = _mocker.CreateInstance<StagedSubmissionRepository>();

        // Act
        await sut.Save(item);

        // Assert
        var saved = _upserts.Should().ContainSingle().Which.Item;
        saved.TimeToLiveSeconds.Should().Be((int)TimeSpan.FromDays(days).TotalSeconds);
        saved.ExpiresAt.Should().Be(_now.UtcDateTime.AddDays(days));
    }

    [Fact(DisplayName =
        "When an existing staged submission is saved again later, then createdAt is kept, updatedAt moves to now and " +
        "a missing or caller-supplied ttl is replaced by the state's ttl, because the repository (not each writer) " +
        "guarantees every item expires.")]
    public async Task resave_keeps_created_and_reasserts_ttl()
    {
        // Arrange
        var item = CreateStagedSubmission();
        var sut = _mocker.CreateInstance<StagedSubmissionRepository>();
        await sut.Save(item);
        var createdAt = item.CreatedAt;
        item.TimeToLiveSeconds = _fixture.Create<int>() % 1000;
        item.State = StagedSubmissionState.Discarded;
        _now = _now.AddHours(_fixture.Create<int>() % 48 + 1);

        // Act
        await sut.Save(item);

        // Assert
        var saved = _upserts.Last().Item;
        saved.CreatedAt.Should().Be(createdAt);
        saved.UpdatedAt.Should().Be(_now.UtcDateTime);
        saved.TimeToLiveSeconds.Should().Be(StagedSubmissionTtl.FinishedSeconds);
        saved.ExpiresAt.Should().Be(_now.UtcDateTime.AddDays(7));
    }

    [Fact(DisplayName =
        "When a staged submission is replaced with the etag it was read with, then the replace is conditional on that " +
        "etag and returns the new etag, because two curators must not both commit the same item.")]
    public async Task try_replace_is_etag_guarded()
    {
        // Arrange
        var item = CreateStagedSubmission(StagedSubmissionState.Committing);
        var etag = _fixture.Create<string>();
        var sut = _mocker.CreateInstance<StagedSubmissionRepository>();

        // Act
        var result = await sut.TryReplace(item, etag);

        // Assert
        result.Should().Be(_replacedEtag);
        item.TimeToLiveSeconds.Should().Be(StagedSubmissionTtl.PendingSeconds);
        _mocker.GetMock<Container>().Verify(c => c.ReplaceItemAsync(
            item,
            item.Id.ToString(),
            new PartitionKey(item.Id.ToString()),
            It.Is<ItemRequestOptions>(o => o.IfMatchEtag == etag),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory(DisplayName =
        "When the etag no longer matches or the item has expired, then TryReplace returns null instead of throwing, " +
        "because the caller reports a concurrent change rather than failing the request.")]
    [InlineData(HttpStatusCode.PreconditionFailed)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task try_replace_returns_null_on_conflict_or_gone(HttpStatusCode status)
    {
        // Arrange
        _mocker.GetMock<Container>()
            .Setup(c => c.ReplaceItemAsync(
                It.IsAny<StagedSubmission>(), It.IsAny<string>(), It.IsAny<PartitionKey?>(),
                It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(CosmosStatus(status));
        var sut = _mocker.CreateInstance<StagedSubmissionRepository>();

        // Act
        var result = await sut.TryReplace(CreateStagedSubmission(), _fixture.Create<string>());

        // Assert
        result.Should().BeNull();
    }

    [Fact(DisplayName =
        "When the Cosmos replace fails for another reason, then TryReplace surfaces it, because only a concurrent " +
        "change or an expired item may be reported as a conflict.")]
    public async Task try_replace_propagates_other_failures()
    {
        // Arrange
        _mocker.GetMock<Container>()
            .Setup(c => c.ReplaceItemAsync(
                It.IsAny<StagedSubmission>(), It.IsAny<string>(), It.IsAny<PartitionKey?>(),
                It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(CosmosStatus(HttpStatusCode.ServiceUnavailable));
        var sut = _mocker.CreateInstance<StagedSubmissionRepository>();

        // Act
        var act = () => sut.TryReplace(CreateStagedSubmission(), _fixture.Create<string>());

        // Assert
        await act.Should().ThrowAsync<CosmosException>();
    }

    [Fact(DisplayName =
        "When a staged submission is missing (never written or purged by Cosmos ttl), then GetById returns null, " +
        "because an expired pending item is simply gone, not an error.")]
    public async Task get_by_id_returns_null_when_missing()
    {
        // Arrange
        var id = _fixture.CreateGuid();
        _mocker.GetMock<Container>()
            .Setup(c => c.ReadItemAsync<StagedSubmission>(
                id.ToString(), new PartitionKey(id.ToString()), It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(CosmosStatus(HttpStatusCode.NotFound));
        var sut = _mocker.CreateInstance<StagedSubmissionRepository>();

        // Act
        var result = await sut.GetById(id);

        // Assert
        result.Should().BeNull();
    }

    [Fact(DisplayName =
        "IStagedSubmissionRepository is wired to CreateStagedSubmissionsContainer and never CreateLookUpsContainer or " +
        "CreateDiscoverySubmissionsContainer, because staged submits live in their own TTL container (Jon, #1211).")]
    public void repository_uses_the_dedicated_staged_submissions_container()
    {
        // Arrange
        var factory = _mocker.GetMock<ICosmosDbContainerFactory>();
        factory.Setup(f => f.CreateStagedSubmissionsContainer()).Returns(_mocker.GetMock<Container>().Object);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRepositories();
        services.Remove(services.First(d => d.ServiceType == typeof(ICosmosDbContainerFactory)));
        services.AddSingleton(factory.Object);
        using var provider = services.BuildServiceProvider();

        // Act
        var repository = provider.GetRequiredService<IStagedSubmissionRepository>();

        // Assert
        repository.Should().BeOfType<StagedSubmissionRepository>();
        factory.Verify(f => f.CreateStagedSubmissionsContainer(), Times.Once);
        factory.Verify(f => f.CreateLookUpsContainer(), Times.Never);
        factory.Verify(f => f.CreateDiscoverySubmissionsContainer(), Times.Never);
    }
}
