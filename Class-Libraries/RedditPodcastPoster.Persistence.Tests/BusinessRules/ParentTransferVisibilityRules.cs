using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Microsoft.Azure.Cosmos.Linq;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Persistence.Providers;
using RedditPodcastPoster.Persistence.Repositories;

namespace RedditPodcastPoster.Persistence.Tests.BusinessRules;

/// <summary>ADR 0008: while a move is unfinished, every read of its id returns one row.</summary>
public class ParentTransferVisibilityRules : IDisposable
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    // Two containers of one type, so each comes from its own mocker.
    private readonly Mock<Container> _podcasts = new AutoMocker().GetMock<Container>();
    private readonly Mock<Container> _newsPodcasts = new AutoMocker().GetMock<Container>();
    private readonly CosmosClient _client = new(
        "https://synthetic.documents.example:443/",
        Convert.ToBase64String(Guid.NewGuid().ToByteArray()),
        new CosmosClientOptions
        {
            UseSystemTextJsonSerializerWithOptions = new JsonSerializerOptionsProvider().GetJsonSerializerOptions()
        });
    private readonly PodcastRepository _podcastRepository;
    private readonly NewsPodcastRepository _newsPodcastRepository;
    private readonly Podcast _podcast;
    private readonly NewsPodcast _newsPodcast;

    private ParentKindTransferJob? _job;

    public ParentTransferVisibilityRules()
    {
        var jobs = _mocker.GetMock<IParentKindTransferJobStore>();
        var claims = _mocker.GetMock<IFileKeyClaimStore>();
        var locks = _mocker.GetMock<IParentKindTransferLockStore>();
        _podcast = _fixture.CreatePodcast();
        _newsPodcast = new NewsPodcast
        {
            Id = _podcast.Id,
            Name = _podcast.Name,
            NewsOrganisationId = _fixture.CreateGuid(),
            NewsOrganisationName = _fixture.CreateTitle()
        };
        _job = new ParentKindTransferJob
        {
            PodcastId = _podcast.Id,
            TargetKind = CatalogueParentKind.NewsPodcast,
            Phase = ParentKindTransferJobPhase.Running
        };
        jobs.Setup(x => x.Get(_podcast.Id)).ReturnsAsync(() => _job);
        jobs.Setup(x => x.GetByTargetKind(CatalogueParentKind.NewsPodcast))
            .Returns(() => Jobs().ToAsyncEnumerable());
        Row(_podcasts, _podcast);
        Row(_newsPodcasts, _newsPodcast);

        _podcastRepository = new PodcastRepository(
            _podcasts.Object, _mocker.GetMock<ILogger<PodcastRepository>>().Object, claims.Object,
            _newsPodcasts.Object, locks.Object, jobs.Object);
        _newsPodcastRepository = new NewsPodcastRepository(
            _newsPodcasts.Object, _mocker.GetMock<ILogger<NewsPodcastRepository>>().Object, claims.Object,
            _podcasts.Object, locks.Object, jobs.Object);
    }

    public void Dispose() => _client.Dispose();

    private IEnumerable<ParentKindTransferJob> Jobs() => _job == null ? [] : [_job];

    private static void Row<T>(Mock<Container> container, T row) where T : class =>
        container.Setup(c => c.ReadItemAsync<T>(
                It.IsAny<string>(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(Mock.Of<ItemResponse<T>>(r => r.Resource == row));

    [Theory(DisplayName =
        "Until an unfinished move has verified its copy, its id reads as the podcast and not as a news podcast.")]
    [InlineData(ParentKindTransferJobPhase.Queued)]
    [InlineData(ParentKindTransferJobPhase.Running)]
    [InlineData(ParentKindTransferJobPhase.Failed)]
    [InlineData(ParentKindTransferJobPhase.Incomplete)]
    public async Task unverified_move_reads_the_source(ParentKindTransferJobPhase phase)
    {
        // Arrange
        _job!.Phase = phase;

        // Act
        var podcast = await _podcastRepository.GetPodcast(_podcast.Id);
        var newsPodcast = await _newsPodcastRepository.GetNewsPodcast(_podcast.Id);

        // Assert
        podcast.Should().BeSameAs(_podcast);
        newsPodcast.Should().BeNull();
    }

    [Theory(DisplayName =
        "Once an unfinished move has verified its copy, its id reads as the news podcast and not as a podcast.")]
    [InlineData(ParentKindTransferJobPhase.Queued)]
    [InlineData(ParentKindTransferJobPhase.Running)]
    [InlineData(ParentKindTransferJobPhase.Failed)]
    [InlineData(ParentKindTransferJobPhase.Incomplete)]
    public async Task verified_move_reads_the_destination(ParentKindTransferJobPhase phase)
    {
        // Arrange
        _job!.Phase = phase;
        _job.CopyVerifiedUtc = DateTime.UtcNow;

        // Act
        var podcast = await _podcastRepository.GetPodcast(_podcast.Id);
        var newsPodcast = await _newsPodcastRepository.GetNewsPodcast(_podcast.Id);

        // Assert
        podcast.Should().BeNull();
        newsPodcast.Should().BeSameAs(_newsPodcast);
    }

    public enum NoOpenMove
    {
        NoJob,
        Completed,
        MoveToAnotherKind
    }

    [Theory(DisplayName = "With no unfinished move to NewsPodcast, neither repository hides a row.")]
    [InlineData(NoOpenMove.NoJob)]
    [InlineData(NoOpenMove.Completed)]
    [InlineData(NoOpenMove.MoveToAnotherKind)]
    public async Task nothing_is_hidden_without_an_open_move(NoOpenMove state)
    {
        // Arrange
        _job!.CopyVerifiedUtc = DateTime.UtcNow;
        switch (state)
        {
            case NoOpenMove.NoJob:
                _job = null;
                break;
            case NoOpenMove.Completed:
                _job.Phase = ParentKindTransferJobPhase.Completed;
                break;
            case NoOpenMove.MoveToAnotherKind:
                _job.TargetKind = CatalogueParentKind.TvShow;
                break;
        }

        // Act
        var podcast = await _podcastRepository.GetPodcast(_podcast.Id);
        var newsPodcast = await _newsPodcastRepository.GetNewsPodcast(_podcast.Id);

        // Assert
        podcast.Should().BeSameAs(_podcast);
        newsPodcast.Should().BeSameAs(_newsPodcast);
    }

    [Theory(DisplayName = "The count of the side an unfinished move hides does not include the moving row.")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task hidden_row_is_not_counted(bool verified)
    {
        // Arrange
        _job!.CopyVerifiedUtc = verified ? DateTime.UtcNow : null;
        var stored = _fixture.CreateDuration().Minutes + 2;
        Counted(_podcasts, stored);
        Counted(_newsPodcasts, stored);

        // Act
        var podcasts = await _podcastRepository.Count();
        var newsPodcasts = await _newsPodcastRepository.Count();

        // Assert
        podcasts.Should().Be(verified ? stored - 1 : stored);
        newsPodcasts.Should().Be(verified ? stored : stored - 1);
    }

    private void Counted(Mock<Container> container, int count)
    {
        var page = _mocker.GetMock<FeedResponse<int>>();
        page.Setup(x => x.GetEnumerator()).Returns(() => new List<int> { count }.GetEnumerator());
        var iterator = _mocker.GetMock<FeedIterator<int>>();
        iterator.SetupGet(x => x.HasMoreResults).Returns(true);
        iterator.Setup(x => x.ReadNextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(page.Object);
        container.Setup(c => c.GetItemQueryIterator<int>(
                It.IsAny<QueryDefinition>(), It.IsAny<string>(), It.IsAny<QueryRequestOptions>()))
            .Returns(iterator.Object);
        var response = _mocker.GetMock<ItemResponse<JsonElement>>();
        response.SetupGet(x => x.Resource).Returns(JsonSerializer.SerializeToElement(new { id = Guid.NewGuid() }));
        container.Setup(c => c.ReadItemAsync<JsonElement>(
                It.IsAny<string>(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(response.Object);
    }

    [Fact(DisplayName = "A list query leaves out the ids an unfinished move hides, in the Cosmos SQL itself.")]
    public void hidden_ids_are_excluded_by_the_query()
    {
        // Arrange
        var hidden = new List<Guid> { _fixture.CreateGuid() };
        var container = _client.GetContainer("db", "catalogue");

        // Act
        var podcastSql = PodcastRepository
            .Visible(container.GetItemLinqQueryable<Podcast>(), hidden)
            .ToQueryDefinition().QueryText;
        var newsPodcastSql = NewsPodcastRepository
            .Visible(container.GetItemLinqQueryable<NewsPodcast>(), hidden)
            .ToQueryDefinition().QueryText;

        // Assert
        podcastSql.Should().Contain("NOT").And.Contain("root[\"id\"]").And.Contain(hidden[0].ToString());
        newsPodcastSql.Should().Contain("NOT").And.Contain("root[\"id\"]").And.Contain(hidden[0].ToString());
    }

    [Fact(DisplayName = "With nothing hidden, a list query is not changed.")]
    public void query_is_unchanged_when_nothing_is_hidden()
    {
        // Arrange
        var query = _client.GetContainer("db", "catalogue").GetItemLinqQueryable<Podcast>();

        // Act
        var visible = PodcastRepository.Visible(query, []);

        // Assert
        visible.Should().BeSameAs(query);
    }
}
