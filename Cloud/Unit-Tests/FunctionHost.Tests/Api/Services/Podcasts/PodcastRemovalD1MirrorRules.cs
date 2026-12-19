using Api.Models;
using Api.Services.Podcasts;
using Azure.Search.Documents;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using Xunit;

namespace FunctionHost.Tests.Api.Services.Podcasts;

/// <summary>
/// #1894: <c>PATCH podcast removed=true</c> deletes every episode of the podcast from Azure search; it deletes them
/// from D1 too, so no row outlives the removal until the weekly reconcile.
/// </summary>
public class PodcastRemovalD1MirrorRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly InMemoryPodcastRepository _podcasts = new();
    private readonly List<string> _d1Deletes = [];

    public PodcastRemovalD1MirrorRules()
    {
        _mocker.Use<IPodcastRepository>(_podcasts);
        // Uninitialised so the Azure delete throws: the D1 mirror must not depend on it.
        _mocker.Use(CreateUninitializedSearchClient());
        _mocker.GetMock<ILogger<PodcastChangeApplier>>();
        _mocker.GetMock<ILogger<PodcastUpdateService>>();
        _mocker.GetMock<ID1SearchSyncClient>()
            .Setup(c => c.DeleteDocuments(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyCollection<string>, CancellationToken>((ids, _) => _d1Deletes.AddRange(ids))
            .ReturnsAsync(D1SearchSyncResult.Empty);
    }

    [Fact(DisplayName =
        "Removing a podcast deletes every one of its episodes from D1, even when the Azure search delete fails, because a removed podcast's episodes must not stay searchable in D1 (#1894).")]
    public async Task removal_deletes_every_episode_from_d1()
    {
        // Arrange
        var (podcast, episodes) = Seed();

        // Act
        var result = await Remove(podcast.Id);

        // Assert
        result.Status.Should().Be(PodcastUpdateStatus.Accepted);
        _d1Deletes.Should().BeEquivalentTo(episodes.Select(e => e.Id.ToString()));
    }

    [Fact(DisplayName =
        "Clearing a podcast's removed flag does not delete its episodes from D1 (#1894).")]
    public async Task un_removal_does_not_delete_from_d1()
    {
        // Arrange
        var (podcast, _) = Seed();

        // Act
        var result = await _mocker.CreateInstance<PodcastUpdateService>().UpdateAsync(
            new PodcastChangeRequestWrapper(podcast.Id, new PodcastChangeRequest { Removed = false }),
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(PodcastUpdateStatus.Accepted);
        _d1Deletes.Should().BeEmpty();
    }

    [Theory(DisplayName =
        "A D1 sync failure (a failed result or a thrown exception) does not fail a podcast removal and is logged at Warning with the stable 'D1 search sync failed' prefix (#1894).")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task d1_failure_does_not_fail_the_removal_and_warns(bool throws)
    {
        // Arrange
        var (podcast, episodes) = Seed();
        var failed = new D1SearchSyncResult(0, 0,
            [new D1SearchSyncFailure(episodes[0].Id.ToString(), D1SearchSyncOperation.Delete, 1, "HTTP 503", DateTime.UtcNow)]);
        var delete = _mocker.GetMock<ID1SearchSyncClient>().Setup(c => c.DeleteDocuments(
            It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()));
        if (throws)
        {
            delete.ThrowsAsync(new HttpRequestException("D1 unreachable"));
        }
        else
        {
            delete.ReturnsAsync(failed);
        }

        // Act
        var result = await Remove(podcast.Id);

        // Assert
        result.Status.Should().Be(PodcastUpdateStatus.Accepted);
        _mocker.GetMock<ILogger<PodcastUpdateService>>().Verify(l => l.Log(
            LogLevel.Warning,
            It.IsAny<EventId>(),
            It.Is<It.IsAnyType>((state, _) => IsD1SyncFailure(state)),
            It.IsAny<Exception?>(),
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
    }

    private (RedditPodcastPoster.Models.Podcasts.Podcast Podcast, List<Episode> Episodes) Seed()
    {
        var podcast = _fixture.CreatePodcast();
        _podcasts.Seed(podcast);
        var episodes = new List<Episode>
        {
            _fixture.CreateStoredEpisode(podcast),
            _fixture.CreateStoredEpisode(podcast)
        };
        _mocker.GetMock<IEpisodeRepository>()
            .Setup(r => r.GetByPodcastId(podcast.Id))
            .Returns(() => episodes.ToAsyncEnumerable());
        return (podcast, episodes);
    }

    private Task<PodcastUpdateResult> Remove(Guid podcastId) =>
        _mocker.CreateInstance<PodcastUpdateService>().UpdateAsync(
            new PodcastChangeRequestWrapper(podcastId, new PodcastChangeRequest { Removed = true }),
            CancellationToken.None);

    private static bool IsD1SyncFailure(object? state) =>
        (state?.ToString() ?? string.Empty).Contains("D1 search sync failed");

#pragma warning disable SYSLIB0050
    private static SearchClient CreateUninitializedSearchClient() =>
        (SearchClient)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(SearchClient));
#pragma warning restore SYSLIB0050
}
