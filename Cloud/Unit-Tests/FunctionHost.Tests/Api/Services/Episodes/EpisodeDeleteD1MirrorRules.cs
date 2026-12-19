using Api.Models;
using Api.Resolvers;
using Api.Services.Episodes;
using Azure.Search.Documents;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.UrlShortening.Services;
using Xunit;

namespace FunctionHost.Tests.Api.Services.Episodes;

/// <summary>
/// #1894: an episode removed from Azure search by a hard delete (or by <c>EpisodeSearchIndexCleanup</c> on any
/// other route) is also deleted from D1, because a hard-deleted Cosmos document leaves the hourly change feed no signal.
/// </summary>
public class EpisodeDeleteD1MirrorRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private PodcastEpisodeResolverResponse _resolved = new(null, null, PodcastEpisodeResolveState.PodcastNotFound);
    private readonly List<string> _d1Deletes = [];

    public EpisodeDeleteD1MirrorRules()
    {
        // The Azure client is uninitialised so every Azure delete throws: the D1 mirror must not depend on it.
        _mocker.Use(new EpisodeSearchIndexCleanup(
            CreateUninitializedSearchClient(),
            _mocker.GetMock<ID1SearchSyncClient>().Object,
            _mocker.GetMock<ILogger<EpisodeSearchIndexCleanup>>().Object));
        _mocker.Use(Microsoft.Extensions.Logging.Abstractions.NullLogger<EpisodeDeleteService>.Instance);
        _mocker.GetMock<IPodcastEpisodeResolver>()
            .Setup(r => r.ResolvePodcast(It.IsAny<PodcastEpisodeResolverRequest>(), It.IsAny<string>()))
            .ReturnsAsync(() => _resolved);
        _mocker.GetMock<IShortnerService>()
            .Setup(s => s.Delete(It.IsAny<PodcastEpisode>()))
            .ReturnsAsync(new RedditPodcastPoster.Cloudflare.Models.DeleteResult(true));
        _mocker.GetMock<IEpisodeRepository>()
            .Setup(r => r.Delete(It.IsAny<Guid>(), It.IsAny<Guid>()))
            .Returns(Task.CompletedTask);
        _mocker.GetMock<ID1SearchSyncClient>()
            .Setup(c => c.DeleteDocuments(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyCollection<string>, CancellationToken>((ids, _) => _d1Deletes.AddRange(ids))
            .ReturnsAsync(D1SearchSyncResult.Empty);
    }

    [Fact(DisplayName =
        "Hard-deleting an episode also deletes its D1 search document, even when the Azure search delete fails, because a hard-deleted Cosmos row leaves the change feed no signal (#1894).")]
    public async Task hard_delete_deletes_the_d1_document()
    {
        // Arrange
        var (podcast, episode) = Resolve();
        var sut = _mocker.CreateInstance<EpisodeDeleteService>();

        // Act
        var result = await sut.DeleteAsync(new PodcastEpisodeRequestWrapper(podcast.Id, episode.Id), CancellationToken.None);

        // Assert
        result.Status.Should().Be(EpisodeDeleteStatus.Deleted);
        _d1Deletes.Should().ContainSingle().Which.Should().Be(episode.Id.ToString());
    }

    [Fact(DisplayName =
        "A refused delete (the episode was already posted to social) leaves its D1 search document alone (#1894).")]
    public async Task refused_delete_does_not_touch_d1()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisode(podcast, e => e.OldTweeted = true);
        _resolved = new PodcastEpisodeResolverResponse(episode, podcast, PodcastEpisodeResolveState.Resolved);
        var sut = _mocker.CreateInstance<EpisodeDeleteService>();

        // Act
        var result = await sut.DeleteAsync(new PodcastEpisodeRequestWrapper(podcast.Id, episode.Id), CancellationToken.None);

        // Assert
        result.Status.Should().Be(EpisodeDeleteStatus.AlreadySocial);
        _d1Deletes.Should().BeEmpty();
    }

    [Theory(DisplayName =
        "A D1 sync failure (a failed result or a thrown exception) does not fail an episode delete and is logged at Warning with the stable 'D1 search sync failed' prefix (#1894).")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task d1_failure_does_not_fail_the_delete_and_warns(bool throws)
    {
        // Arrange
        var (podcast, episode) = Resolve();
        var failed = new D1SearchSyncResult(0, 0,
            [new D1SearchSyncFailure(episode.Id.ToString(), D1SearchSyncOperation.Delete, 1, "HTTP 503", DateTime.UtcNow)]);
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

        var sut = _mocker.CreateInstance<EpisodeDeleteService>();

        // Act
        var result = await sut.DeleteAsync(new PodcastEpisodeRequestWrapper(podcast.Id, episode.Id), CancellationToken.None);

        // Assert
        result.Status.Should().Be(EpisodeDeleteStatus.Deleted);
        _mocker.GetMock<IEpisodeRepository>().Verify(r => r.Delete(podcast.Id, episode.Id), Times.Once);
        _mocker.GetMock<ILogger<EpisodeSearchIndexCleanup>>().Verify(l => l.Log(
            LogLevel.Warning,
            It.IsAny<EventId>(),
            It.Is<It.IsAnyType>((state, _) => IsD1SyncFailure(state)),
            It.IsAny<Exception?>(),
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
    }

    [Fact(DisplayName =
        "Deleting many documents by id (a parent or podcast removal) deletes every id from D1 in one mirror call and sends nothing for an empty list (#1894).")]
    public async Task bulk_delete_mirrors_every_id_and_nothing_when_empty()
    {
        // Arrange
        var sut = _mocker.Get<EpisodeSearchIndexCleanup>();
        var ids = new[] { _fixture.CreateGuid(), _fixture.CreateGuid(), _fixture.CreateGuid() };

        // Act
        await sut.DeleteSearchEntries("A parent", ids, CancellationToken.None);
        await sut.DeleteSearchEntries("A parent", [], CancellationToken.None);

        // Assert
        _d1Deletes.Should().BeEquivalentTo(ids.Select(id => id.ToString()));
        _mocker.GetMock<ID1SearchSyncClient>().Verify(c => c.DeleteDocuments(
            It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    private (RedditPodcastPoster.Models.Podcasts.Podcast Podcast, Episode Episode) Resolve()
    {
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisode(podcast);
        _resolved = new PodcastEpisodeResolverResponse(episode, podcast, PodcastEpisodeResolveState.Resolved);
        return (podcast, episode);
    }

    private static bool IsD1SyncFailure(object? state) =>
        (state?.ToString() ?? string.Empty).Contains("D1 search sync failed");

#pragma warning disable SYSLIB0050
    private static SearchClient CreateUninitializedSearchClient() =>
        (SearchClient)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(SearchClient));
#pragma warning restore SYSLIB0050
}
