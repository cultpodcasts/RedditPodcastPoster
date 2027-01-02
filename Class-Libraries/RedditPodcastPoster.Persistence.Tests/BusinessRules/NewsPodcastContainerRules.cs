using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Factories;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Persistence.Extensions;
using RedditPodcastPoster.Persistence.Repositories;

namespace RedditPodcastPoster.Persistence.Tests.BusinessRules;

/// <summary>ADR 0008: one id is in the Podcasts or the NewsPodcasts container, except during a transfer.</summary>
public class NewsPodcastContainerRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    // Two containers of one type, so each comes from its own mocker.
    private readonly Mock<Container> _podcasts = new AutoMocker().GetMock<Container>();
    private readonly Mock<Container> _newsPodcasts = new AutoMocker().GetMock<Container>();
    private readonly Mock<IFileKeyClaimStore> _claims;
    private readonly Mock<IParentKindTransferLockStore> _locks;
    private readonly Mock<IParentKindTransferJobStore> _jobs;
    private readonly PodcastRepository _podcastRepository;
    private readonly NewsPodcastRepository _newsPodcastRepository;
    private readonly Podcast _podcast;
    private readonly NewsPodcast _newsPodcast;

    private ParentKindTransferLockHandle _handle;
    private ParentKindTransferLock? _marker;
    private ParentKindTransferJob? _job;

    public NewsPodcastContainerRules()
    {
        _claims = _mocker.GetMock<IFileKeyClaimStore>();
        _locks = _mocker.GetMock<IParentKindTransferLockStore>();
        _jobs = _mocker.GetMock<IParentKindTransferJobStore>();
        _podcast = _fixture.CreatePodcast();
        _newsPodcast = new NewsPodcast
        {
            Id = _podcast.Id,
            Name = _podcast.Name,
            FileKey = _podcast.FileKey,
            NewsOrganisationId = _fixture.CreateGuid(),
            NewsOrganisationName = _fixture.CreateTitle()
        };
        _handle = new ParentKindTransferLockHandle(
            _podcast.Id, _fixture.CreateGuid(), _fixture.Create<string>(), CatalogueParentKind.NewsPodcast,
            DateTime.UtcNow);
        _marker = new ParentKindTransferLock { Id = _podcast.Id, AttemptId = _handle.AttemptId };
        _job = new ParentKindTransferJob
        {
            PodcastId = _podcast.Id,
            TargetKind = CatalogueParentKind.NewsPodcast,
            Phase = ParentKindTransferJobPhase.Running
        };
        _locks.Setup(x => x.TryGet(_podcast.Id)).ReturnsAsync(() => _marker);
        _jobs.Setup(x => x.Get(_podcast.Id)).ReturnsAsync(() => _job);
        Stored(_podcasts, false);
        Stored(_newsPodcasts, false);

        _podcastRepository = new PodcastRepository(
            _podcasts.Object, _mocker.GetMock<ILogger<PodcastRepository>>().Object, _claims.Object, _newsPodcasts.Object,
            _locks.Object, _jobs.Object);
        _newsPodcastRepository = new NewsPodcastRepository(
            _newsPodcasts.Object, _mocker.GetMock<ILogger<NewsPodcastRepository>>().Object, _claims.Object, _podcasts.Object,
            _locks.Object, _jobs.Object);
    }

    private static CosmosException NotFound() => new("synthetic", HttpStatusCode.NotFound, 0, string.Empty, 0);

    private void Stored(Mock<Container> container, bool present)
    {
        var read = container.Setup(c => c.ReadItemAsync<JsonElement>(
            It.IsAny<string>(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(),
            It.IsAny<CancellationToken>()));
        if (!present)
        {
            read.ThrowsAsync(NotFound());
            return;
        }

        var document = JsonSerializer.SerializeToElement(new { id = _podcast.Id });
        var response = _mocker.GetMock<ItemResponse<JsonElement>>();
        response.SetupGet(x => x.Resource).Returns(document);
        read.ReturnsAsync(response.Object);
    }

    private static int Upserts(Mock<Container> container) =>
        container.Invocations.Count(x => x.Method.Name == nameof(Container.UpsertItemAsync));

    [Fact(DisplayName = "Saving a podcast whose id is not a news podcast writes it.")]
    public async Task podcast_with_a_free_id_is_written()
    {
        // Arrange

        // Act
        await _podcastRepository.Save(_podcast);

        // Assert
        Upserts(_podcasts).Should().Be(1);
        _claims.Verify(x => x.Acknowledge(_podcast.FileKey, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "Saving a news podcast whose id is not a podcast writes it and keeps its file key claimed.")]
    public async Task news_podcast_with_a_free_id_is_written()
    {
        // Arrange

        // Act
        await _newsPodcastRepository.Save(_newsPodcast);

        // Assert
        Upserts(_newsPodcasts).Should().Be(1);
        _claims.Verify(x => x.Acknowledge(_newsPodcast.FileKey, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "Saving a podcast whose id the NewsPodcasts container holds is refused, because one id is never in both.")]
    public async Task podcast_save_is_refused_when_the_id_is_a_news_podcast()
    {
        // Arrange
        Stored(_newsPodcasts, true);

        // Act
        var save = () => _podcastRepository.Save(_podcast);

        // Assert
        (await save.Should().ThrowAsync<ParentInOtherContainerException>()).Which.ParentId.Should().Be(_podcast.Id);
        Upserts(_podcasts).Should().Be(0);
    }

    [Fact(DisplayName =
        "Saving a news podcast whose id the Podcasts container holds is refused, because one id is never in both.")]
    public async Task news_podcast_save_is_refused_when_the_id_is_a_podcast()
    {
        // Arrange
        Stored(_podcasts, true);

        // Act
        var save = () => _newsPodcastRepository.Save(_newsPodcast);

        // Assert
        await save.Should().ThrowAsync<ParentInOtherContainerException>();
        Upserts(_newsPodcasts).Should().Be(0);
    }

    [Fact(DisplayName =
        "A transfer holding its lock and running job writes the news podcast while the podcast row still exists.")]
    public async Task transfer_writes_the_news_podcast_beside_the_source_row()
    {
        // Arrange
        Stored(_podcasts, true);

        // Act
        await _newsPodcastRepository.SaveForTransfer(_newsPodcast, _handle);

        // Assert
        Upserts(_newsPodcasts).Should().Be(1);
    }

    [Fact(DisplayName =
        "A transfer holding its lock and running job writes the podcast back while the news podcast row still exists.")]
    public async Task transfer_writes_the_podcast_beside_the_source_row()
    {
        // Arrange
        Stored(_newsPodcasts, true);

        // Act
        await _podcastRepository.SaveForTransfer(_podcast, _handle);

        // Assert
        Upserts(_podcasts).Should().Be(1);
    }

    public enum Lost
    {
        MarkerGone,
        MarkerTakenOver,
        NoJob,
        JobFinished,
        JobQueued,
        JobForAnotherKind,
        HandleForAnotherKind,
        HandleForAnotherId
    }

    [Theory(DisplayName =
        "A transfer write is refused unless this attempt holds the NewsPodcast transfer lock of that id and its job " +
        "is running, because only a transfer may write past the one-container rule.")]
    [InlineData(Lost.MarkerGone)]
    [InlineData(Lost.MarkerTakenOver)]
    [InlineData(Lost.NoJob)]
    [InlineData(Lost.JobFinished)]
    [InlineData(Lost.JobQueued)]
    [InlineData(Lost.JobForAnotherKind)]
    [InlineData(Lost.HandleForAnotherKind)]
    [InlineData(Lost.HandleForAnotherId)]
    public async Task transfer_write_without_the_transfer_is_refused(Lost lost)
    {
        // Arrange
        switch (lost)
        {
            case Lost.MarkerGone:
                _marker = null;
                break;
            case Lost.MarkerTakenOver:
                _marker!.AttemptId = _fixture.CreateGuid();
                break;
            case Lost.NoJob:
                _job = null;
                break;
            case Lost.JobFinished:
                _job!.Phase = ParentKindTransferJobPhase.Completed;
                break;
            case Lost.JobQueued:
                _job!.Phase = ParentKindTransferJobPhase.Queued;
                break;
            case Lost.JobForAnotherKind:
                _job!.TargetKind = CatalogueParentKind.TvShow;
                break;
            case Lost.HandleForAnotherKind:
                _handle = _handle with { TargetKind = CatalogueParentKind.NewsOrganisation };
                break;
            case Lost.HandleForAnotherId:
                _handle = _handle with { PodcastId = _fixture.CreateGuid() };
                break;
        }

        // Act
        var saveNewsPodcast = () => _newsPodcastRepository.SaveForTransfer(_newsPodcast, _handle);
        var savePodcast = () => _podcastRepository.SaveForTransfer(_podcast, _handle);

        // Assert
        await saveNewsPodcast.Should().ThrowAsync<ParentKindTransferNotHeldException>();
        await savePodcast.Should().ThrowAsync<ParentKindTransferNotHeldException>();
        Upserts(_newsPodcasts).Should().Be(0);
        Upserts(_podcasts).Should().Be(0);
    }

    [Fact(DisplayName = "A news podcast is read by its id, and an id with no row is no news podcast.")]
    public async Task news_podcast_is_read_by_id()
    {
        // Arrange
        var missing = _fixture.CreateGuid();
        _job = null;
        _newsPodcasts.Setup(c => c.ReadItemAsync<NewsPodcast>(
                It.IsAny<string>(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(NotFound());
        _newsPodcasts.Setup(c => c.ReadItemAsync<NewsPodcast>(
                _newsPodcast.Id.ToString(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(Mock.Of<ItemResponse<NewsPodcast>>(r => r.Resource == _newsPodcast));

        // Act
        var found = await _newsPodcastRepository.GetNewsPodcast(_newsPodcast.Id);
        var absent = await _newsPodcastRepository.GetNewsPodcast(missing);

        // Assert
        found.Should().BeSameAs(_newsPodcast);
        absent.Should().BeNull();
    }

    [Fact(DisplayName = "Deleting a news podcast that has no row succeeds, so a resumed transfer can repeat it.")]
    public async Task delete_is_idempotent()
    {
        // Arrange
        _newsPodcasts.Setup(c => c.DeleteItemAsync<NewsPodcast>(
                It.IsAny<string>(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(NotFound());

        // Act
        var delete = () => _newsPodcastRepository.Delete(_newsPodcast.Id);

        // Assert
        await delete.Should().NotThrowAsync();
    }

    [Fact(DisplayName =
        "An organisation rename patches only a news podcast's organisation name, and reports a news podcast that no " +
        "longer exists.")]
    public async Task organisation_name_is_patched_alone()
    {
        // Arrange
        IReadOnlyList<PatchOperation>? patched = null;
        var missing = _fixture.CreateGuid();
        _newsPodcasts.Setup(c => c.PatchItemAsync<System.Text.Json.Nodes.JsonObject>(
                It.IsAny<string>(), It.IsAny<PartitionKey>(), It.IsAny<IReadOnlyList<PatchOperation>>(),
                It.IsAny<PatchItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .Callback((string _, PartitionKey _, IReadOnlyList<PatchOperation> operations,
                PatchItemRequestOptions _, CancellationToken _) => patched = operations)
            .ReturnsAsync(Mock.Of<ItemResponse<System.Text.Json.Nodes.JsonObject>>());
        _newsPodcasts.Setup(c => c.PatchItemAsync<System.Text.Json.Nodes.JsonObject>(
                missing.ToString(), It.IsAny<PartitionKey>(), It.IsAny<IReadOnlyList<PatchOperation>>(),
                It.IsAny<PatchItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(NotFound());

        // Act
        var found = await _newsPodcastRepository.PatchNewsOrganisationName(_newsPodcast.Id, _fixture.CreateTitle());
        var absent = await _newsPodcastRepository.PatchNewsOrganisationName(missing, _fixture.CreateTitle());

        // Assert
        found.Should().BeTrue();
        absent.Should().BeFalse();
        patched.Should().ContainSingle().Which.Path.Should().Be("/newsOrganisationName");
    }

    [Fact(DisplayName =
        "The repositories are registered with a transfer writer for each kind, over the same repository instance.")]
    public void transfer_writers_are_the_registered_repositories()
    {
        // Arrange
        var factory = _mocker.GetMock<ICosmosDbContainerFactory>();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRepositories();
        services.AddSingleton(factory.Object);
        services.AddSingleton(_claims.Object);
        using var provider = services.BuildServiceProvider();

        // Act
        var podcastWriter = provider.GetRequiredService<IParentKindTransferWriter<Podcast>>();
        var newsPodcastWriter = provider.GetRequiredService<IParentKindTransferWriter<NewsPodcast>>();

        // Assert
        podcastWriter.Should().BeSameAs(provider.GetRequiredService<IPodcastRepository>());
        newsPodcastWriter.Should().BeSameAs(provider.GetRequiredService<INewsPodcastRepository>());
        factory.Verify(x => x.CreateNewsPodcastsContainer(), Times.AtLeastOnce);
    }
}
